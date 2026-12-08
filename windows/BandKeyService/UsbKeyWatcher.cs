namespace BandKeyService;

/// <summary>
/// 登录场景门禁：只有凭证提供程序处于登录/解锁场景时才允许自动解锁。
/// Task 6 由 PipeServer 实现。
/// </summary>
public interface IUnlockScenarioGate
{
    bool IsUnlockScenarioActive { get; }
}

public sealed record UsbKeyWatcherOptions(
    TimeSpan PollInterval,
    TimeSpan ProbeTimeout,
    TimeSpan RetryWindow)
{
    public static UsbKeyWatcherOptions Default { get; } = new(
        TimeSpan.FromSeconds(2),
        TimeSpan.FromSeconds(2),
        TimeSpan.FromSeconds(10));
}

/// <summary>
/// 轮询可移动卷，把一次插入转换成一次自动解锁请求（设计 §6.5）。
/// 一次插入只触发一次：卷拔出前不会因为轮询或 CP 重连再次触发。
/// 设备读取在独立任务中执行并带超时，轮询循环不会被挂起的 U 盘 IO 阻塞。
/// </summary>
public sealed class UsbKeyWatcher : IAsyncDisposable
{
    private readonly IUsbVolumeSource _volumes;
    private readonly IUsbKeyProbe _probe;
    private readonly UsbKeyStore _keys;
    private readonly AutoUnlockState _autoUnlock;
    private readonly IUnlockScenarioGate _scenario;
    private readonly Func<bool> _credentialsUsable;
    private readonly UnlockActivityState _activity;
    private readonly UnlockOutcomeStore _outcomes;
    private readonly UsbKeyWatcherOptions _options;
    private readonly TimeProvider _time;
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _tickGate = new(1, 1);

    // 所有状态都在 _gate 内访问；卷标识统一按 OrdinalIgnoreCase 比较。
    private readonly object _gate = new();
    private readonly HashSet<string> _present = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _consumed = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTimeOffset> _firstSeen = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> _discoveredRound = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, UsbVolume> _volumesById = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Task<UsbKeyProbeResult>> _probes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTimeOffset> _probeStarted = new(StringComparer.OrdinalIgnoreCase);

    private Task? _loopTask;
    private long _round;
    private bool _started;
    private bool _disposed;

    public UsbKeyWatcher(
        IUsbVolumeSource volumes,
        IUsbKeyProbe probe,
        UsbKeyStore keys,
        AutoUnlockState autoUnlock,
        IUnlockScenarioGate gate,
        Func<bool> credentialsUsable,
        UnlockActivityState activity,
        UnlockOutcomeStore outcomes,
        UsbKeyWatcherOptions? options = null,
        TimeProvider? time = null)
    {
        _volumes = volumes ?? throw new ArgumentNullException(nameof(volumes));
        _probe = probe ?? throw new ArgumentNullException(nameof(probe));
        _keys = keys ?? throw new ArgumentNullException(nameof(keys));
        _autoUnlock = autoUnlock ?? throw new ArgumentNullException(nameof(autoUnlock));
        _scenario = gate ?? throw new ArgumentNullException(nameof(gate));
        _credentialsUsable = credentialsUsable ?? throw new ArgumentNullException(nameof(credentialsUsable));
        _activity = activity ?? throw new ArgumentNullException(nameof(activity));
        _outcomes = outcomes ?? throw new ArgumentNullException(nameof(outcomes));
        _options = options ?? UsbKeyWatcherOptions.Default;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>仅开发用的合成卷源支持“拔出再插入”测试命令。</summary>
    public bool SupportsReplugTest => _volumes is TestUsbVolumeSource;

    /// <summary>
    /// 服务启动时把当前已在位的卷同时标记为已处理，开机或重启不会触发解锁。
    /// 用户需要在锁屏界面重新插拔一次。
    /// </summary>
    public void Seed()
    {
        IReadOnlyList<UsbVolume> volumes;
        try
        {
            volumes = _volumes.Enumerate();
        }
        catch (Exception ex)
        {
            ServiceLog.Write($"[usb] seed enumerate failed: {ex.Message}");
            return;
        }

        lock (_gate)
        {
            foreach (var volume in volumes)
            {
                if (volume is null || string.IsNullOrEmpty(volume.VolumeGuid))
                {
                    continue;
                }

                _present.Add(volume.VolumeGuid);
                _consumed.Add(volume.VolumeGuid);
                _volumesById[volume.VolumeGuid] = volume;
            }
        }
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_started || _disposed)
            {
                return;
            }

            _started = true;
        }

        Seed();
        _loopTask = Task.Run(() => RunLoopAsync(_cts.Token));
    }

    /// <summary>
    /// 执行一轮枚举、门禁判断和探测结果处理。测试可直接调用；
    /// 轮询循环通过 <see cref="Start"/> 串行调用同一个入口。
    /// </summary>
    public async Task TickAsync(CancellationToken ct = default)
    {
        await _tickGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            IReadOnlyList<UsbVolume> volumes;
            try
            {
                volumes = _volumes.Enumerate();
            }
            catch (Exception ex)
            {
                ServiceLog.Write($"[usb] volume enumerate failed: {ex.Message}");
                return;
            }

            var now = _time.GetUtcNow();
            UpdatePresent(volumes, now);
            Precheck(now);
            HandleProbeResults(CollectProbeResults(now), now);
        }
        finally
        {
            _tickGate.Release();
        }
    }

    /// <summary>
    /// 开发用：模拟拔出再插入，清空插入状态后立即跑一轮。
    /// 被放弃的探测任务不等待，由后续超时或结果自行收敛。
    /// </summary>
    public async Task ReplugAsync()
    {
        lock (_gate)
        {
            _present.Clear();
            _consumed.Clear();
            _firstSeen.Clear();
            _discoveredRound.Clear();
            _volumesById.Clear();
            _probes.Clear();
            _probeStarted.Clear();
        }

        await TickAsync().ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        try
        {
            _cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 已释放时忽略
        }

        var loop = _loopTask;
        if (loop is not null)
        {
            try
            {
                // 只等轮询循环退出，最多 3 秒；不等待可能挂起的设备 IO。
                await loop.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                ServiceLog.Write("[usb] watcher stop timeout");
            }
            catch
            {
                // 取消导致的异常无需上报
            }
        }

        _cts.Dispose();
        _tickGate.Dispose();
    }

    private async Task RunLoopAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(_options.PollInterval, _time);
        try
        {
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                try
                {
                    await TickAsync(token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    ServiceLog.Write($"[usb] poll failed: {ex.Message}");
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // 正常停止
        }
        catch (Exception ex)
        {
            ServiceLog.Write($"[usb] watcher loop failed: {ex.Message}");
        }
    }

    private void UpdatePresent(IReadOnlyList<UsbVolume> volumes, DateTimeOffset now)
    {
        var removed = new List<string>();
        lock (_gate)
        {
            // 同一轮枚举中首次出现的卷共享一个 round；触发时据此消费同轮其他卷。
            _round++;
            var currentRound = _round;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var volume in volumes)
            {
                if (volume is null || string.IsNullOrEmpty(volume.VolumeGuid))
                {
                    continue;
                }

                seen.Add(volume.VolumeGuid);
                _volumesById[volume.VolumeGuid] = volume;
                if (_present.Add(volume.VolumeGuid))
                {
                    _firstSeen[volume.VolumeGuid] = now;
                    _discoveredRound[volume.VolumeGuid] = currentRound;
                }
            }

            foreach (var id in _present)
            {
                if (!seen.Contains(id))
                {
                    removed.Add(id);
                }
            }

            foreach (var id in removed)
            {
                RemoveLocked(id);
            }
        }
    }

    /// <summary>
    /// 对每个未消费的在位卷判断是否值得探测。门禁、凭据和已有请求都会直接消费本次插入，
    /// 不触发也不叠加；只有通过判断的卷才启动探测，且每个卷最多一个在途任务。
    /// </summary>
    private void Precheck(DateTimeOffset now)
    {
        var toStart = new List<UsbVolume>();
        var ignored = new List<(string Id, string Reason)>();
        lock (_gate)
        {
            foreach (var id in _present)
            {
                if (_consumed.Contains(id) || !_volumesById.TryGetValue(id, out var volume))
                {
                    continue;
                }

                string? reason = null;
                if (!_scenario.IsUnlockScenarioActive)
                {
                    reason = "not_locked";
                }
                else if (!_credentialsUsable() || _autoUnlock.CredentialRejected)
                {
                    reason = "credential_unavailable";
                }
                else if (_autoUnlock.HasPendingAutoUnlock)
                {
                    reason = "already_pending";
                }

                if (reason is not null)
                {
                    ConsumeLocked(id);
                    ignored.Add((id, reason));
                    continue;
                }

                if (!_probes.ContainsKey(id))
                {
                    toStart.Add(volume);
                }
            }
        }

        foreach (var (id, reason) in ignored)
        {
            ServiceLog.Write($"[usb] ignored volume={id} reason={reason}");
        }

        foreach (var volume in toStart)
        {
            var task = StartProbe(volume);
            lock (_gate)
            {
                _probes[volume.VolumeGuid] = task;
                _probeStarted[volume.VolumeGuid] = now;
            }
        }
    }

    private Task<UsbKeyProbeResult> StartProbe(UsbVolume volume)
    {
        // 设备 IO 不占用轮询线程；任务超时后被放弃，不等待也不会阻塞 TickAsync。
        return Task.Run(() =>
        {
            try
            {
                return _probe.Probe(volume);
            }
            catch (Exception ex)
            {
                ServiceLog.Write($"[usb] probe failed volume={volume.VolumeGuid}: {ex.GetType().Name}");
                return UsbKeyProbeResult.Transient("probe_error");
            }
        });
    }

    private List<ProbeOutcome> CollectProbeResults(DateTimeOffset now)
    {
        var results = new List<ProbeOutcome>();
        lock (_gate)
        {
            foreach (var pair in _probes.ToArray())
            {
                var task = pair.Value;
                var started = _probeStarted.TryGetValue(pair.Key, out var at) ? at : now;
                if (task.IsCompleted)
                {
                    _probes.Remove(pair.Key);
                    _probeStarted.Remove(pair.Key);
                    results.Add(new ProbeOutcome(
                        pair.Key,
                        task.Status == TaskStatus.RanToCompletion
                            ? task.Result
                            : UsbKeyProbeResult.Transient("probe_error")));
                }
                else if (now - started >= _options.ProbeTimeout)
                {
                    // 超时的任务无法强制终止，直接移除引用作为后台任务放弃。
                    _probes.Remove(pair.Key);
                    _probeStarted.Remove(pair.Key);
                    results.Add(new ProbeOutcome(pair.Key, UsbKeyProbeResult.Transient("read_timeout")));
                }
            }
        }

        return results;
    }

    private void HandleProbeResults(IReadOnlyList<ProbeOutcome> results, DateTimeOffset now)
    {
        var logs = new List<string>();
        var handled = false;

        foreach (var outcome in results)
        {
            lock (_gate)
            {
                if (!_present.Contains(outcome.Id) || _consumed.Contains(outcome.Id))
                {
                    continue;
                }
            }

            switch (outcome.Result.Status)
            {
                case UsbProbeStatus.Matched:
                    var key = outcome.Result.Key;
                    if (key is null)
                    {
                        Consume(outcome.Id);
                        logs.Add($"[usb] ignored volume={outcome.Id} reason=unknown_key");
                        break;
                    }

                    if (!handled)
                    {
                        handled = true;
                        if (!_scenario.IsUnlockScenarioActive)
                        {
                            Consume(outcome.Id);
                            logs.Add($"[usb] ignored volume={outcome.Id} reason=not_locked");
                            break;
                        }

                        if (_autoUnlock.HasPendingAutoUnlock)
                        {
                            Consume(outcome.Id);
                            logs.Add($"[usb] ignored volume={outcome.Id} reason=already_pending");
                            break;
                        }

                        var requestId = _autoUnlock.RequestAutoUnlock();
                        if (requestId > 0)
                        {
                            _outcomes.MarkAccepted(requestId);
                            _activity.RecordUsb(key.Name);
                            _keys.Touch(key.KeyId, now);

                            // 同一轮首次出现的其他卷一并消费，慢探测晚到也不能再叠加请求。
                            ConsumeRound(outcome.Id);
                            logs.Add($"[usb] triggered key={ShortKeyId(key.KeyId)} volume={outcome.Id} request={requestId}");
                        }
                        else
                        {
                            logs.Add($"[usb] trigger skipped key={ShortKeyId(key.KeyId)} volume={outcome.Id} reason=not_ready");
                        }
                    }
                    else
                    {
                        // 同一轮最多处理一次，其余匹配卷直接消费，避免叠加请求。
                        logs.Add($"[usb] ignored volume={outcome.Id} reason=already_handled");
                    }

                    Consume(outcome.Id);
                    break;

                case UsbProbeStatus.Ignored:
                    Consume(outcome.Id);
                    logs.Add($"[usb] ignored volume={outcome.Id} reason={outcome.Result.Reason}");
                    break;

                case UsbProbeStatus.Transient:
                    if (now - FirstSeen(outcome.Id, now) >= _options.RetryWindow)
                    {
                        Consume(outcome.Id);
                        logs.Add($"[usb] ignored volume={outcome.Id} reason=read_timeout");
                    }
                    else
                    {
                        logs.Add($"[usb] probe retry volume={outcome.Id} reason={outcome.Result.Reason}");
                    }

                    break;
            }
        }

        foreach (var log in logs)
        {
            ServiceLog.Write(log);
        }
    }

    private DateTimeOffset FirstSeen(string id, DateTimeOffset fallback)
    {
        lock (_gate)
        {
            return _firstSeen.TryGetValue(id, out var at) ? at : fallback;
        }
    }

    private void Consume(string id)
    {
        lock (_gate)
        {
            ConsumeLocked(id);
        }
    }

    /// <summary>
    /// 一次触发后消费同一轮首次出现的其他卷，避免慢探测晚到后再次叠加请求。
    /// 只影响同一 round；之后新插入的卷仍可正常触发。
    /// </summary>
    private void ConsumeRound(string triggerId)
    {
        lock (_gate)
        {
            if (!_discoveredRound.TryGetValue(triggerId, out var round))
            {
                ConsumeLocked(triggerId);
                return;
            }

            foreach (var pair in _discoveredRound)
            {
                if (pair.Value != round ||
                    !_present.Contains(pair.Key) ||
                    _consumed.Contains(pair.Key))
                {
                    continue;
                }

                _consumed.Add(pair.Key);
                _firstSeen.Remove(pair.Key);
                _probes.Remove(pair.Key);
                _probeStarted.Remove(pair.Key);
            }
        }
    }

    private void ConsumeLocked(string id)
    {
        _consumed.Add(id);
        _probes.Remove(id);
        _probeStarted.Remove(id);
    }

    private void RemoveLocked(string id)
    {
        _present.Remove(id);
        _consumed.Remove(id);
        _firstSeen.Remove(id);
        _discoveredRound.Remove(id);
        _volumesById.Remove(id);
        _probes.Remove(id);
        _probeStarted.Remove(id);
    }

    private static string ShortKeyId(string keyId) =>
        keyId.Length <= 8 ? keyId : keyId[..8];

    private sealed record ProbeOutcome(string Id, UsbKeyProbeResult Result);
}
