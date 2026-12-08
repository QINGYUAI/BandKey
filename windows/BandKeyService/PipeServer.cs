using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace BandKeyService;

/// <summary>
/// 三条命名管道：
/// - BandKeyPipe：凭据提供程序专用，双向，SYSTEM 全权限。
/// - BandKeyTrayPipe：托盘专用，双向，允许已认证用户读写，用于安全保存凭据、
///   查询状态、管理设备和转发 BLE RPC。
/// - BandKeyUnlock：旧版单向通知管道，保留兼容，避免升级后解锁链路中断。
/// </summary>
public sealed class PipeServer : IAsyncDisposable, IUnlockScenarioGate
{
    public const string CpPipeName = "BandKeyPipe";
    public const string TrayPipeName = "BandKeyTrayPipe";
    public const string LegacyPipeName = "BandKeyUnlock";

    private static readonly Encoding Utf8 = new UTF8Encoding(false);

    private readonly DeviceStore _store;
    private readonly PairingManager _pairing;
    private readonly AutoUnlockState _state;
    private readonly CredentialStore _credentials;
    private readonly UnlockActivityState _activity;
    private readonly UnlockOutcomeStore _outcomes;
    private readonly UsbKeyStore _usbKeys;
    private readonly UsbKeyEnrollment _enrollment;
    private readonly IUsbVolumeSource _volumes;
    private readonly bool _devMode;
    private readonly string _cpPipeName;
    private readonly string _trayPipeName;
    private readonly string _legacyPipeName;
    private readonly CancellationTokenSource _cts = new();
    private readonly object _gate = new();
    private readonly SemaphoreSlim _trayConnectionSlots = new(
        NetworkGuard.MaxTrayConnections,
        NetworkGuard.MaxTrayConnections);
    private readonly List<NamedPipeServerStream> _legacyClients = new();
    private CpConnection? _cpConnection;
    private UsbKeyWatcher? _usbWatcher;
    private Task? _cpLoop;
    private Task? _trayLoop;
    private Task? _legacyLoop;
    private Func<string, string>? _rpcHandler;
    private LanListener? _lan;
    // 场景门禁会被 watcher 在持有自身锁时读取，因此保持无锁快照。
    private volatile bool _cpConnected;
    // -1：已连接但未上报场景（旧版 CP，兼容放行）；0：场景被拒绝；1/2：登录/解锁场景。
    private volatile int _cpScenario = -1;

    public PipeServer(
        DeviceStore store,
        PairingManager pairing,
        AutoUnlockState state,
        CredentialStore credentials,
        UnlockActivityState activity,
        UnlockOutcomeStore outcomes,
        UsbKeyStore usbKeys,
        UsbKeyEnrollment enrollment,
        IUsbVolumeSource volumes,
        bool devMode = false,
        string? pipeSuffix = null)
    {
        _store = store;
        _pairing = pairing;
        _state = state;
        _credentials = credentials;
        _activity = activity;
        _outcomes = outcomes;
        _usbKeys = usbKeys;
        _enrollment = enrollment;
        _volumes = volumes;
        _devMode = devMode;
        var suffix = string.IsNullOrWhiteSpace(pipeSuffix) ? "" : pipeSuffix.Trim();
        _cpPipeName = CpPipeName + suffix;
        _trayPipeName = TrayPipeName + suffix;
        _legacyPipeName = LegacyPipeName + suffix;
        _state.AutoUnlockRequested += OnAutoUnlockRequested;
        _state.UnlockReadyChanged += OnUnlockReadyChanged;
    }

    public void SetRpcHandler(Func<string, string> handler) => _rpcHandler = handler;

    public void SetLanListener(LanListener lan) => _lan = lan;

    public void SetUsbWatcher(UsbKeyWatcher watcher) => _usbWatcher = watcher;

    public int UsbKeyCount => _usbKeys.Count;

    /// <summary>
    /// 登录场景门禁：CP 已连接且未上报场景（旧版 CP）或上报了登录/解锁场景时允许。
    /// watcher 可能在持有自身锁时读取，因此不能获取 _gate。
    /// </summary>
    public bool IsUnlockScenarioActive
    {
        get
        {
            // 与 OnAutoUnlockRequested 的快照顺序一致：先读连接状态，再读场景；
            // 连接时先写场景、再写连接状态，避免读到新连接配旧场景。
            if (!_cpConnected)
            {
                return false;
            }

            var scenario = _cpScenario;
            return scenario == -1 || scenario == 1 || scenario == 2;
        }
    }

    public bool IsCredentialProviderConnected
    {
        get
        {
            lock (_gate)
            {
                return _cpConnection is not null;
            }
        }
    }

    public void Start()
    {
        _cpLoop = Task.Run(() => RunCpLoopAsync(_cts.Token));
        _trayLoop = Task.Run(() => RunTrayLoopAsync(_cts.Token));
        // 开发模式不注册旧管道，避免与已安装服务占用同名管道。
        _legacyLoop = _devMode ? Task.CompletedTask : Task.Run(() => RunLegacyLoopAsync(_cts.Token));
    }

    public void BroadcastReady()
    {
        SendToCp($"UNLOCK_READY:{(_state.UnlockReady && IsUnlockScenarioActive ? "true" : "false")}");
    }

    private void OnUnlockReadyChanged(bool ready)
    {
        SendToCp($"UNLOCK_READY:{(ready && IsUnlockScenarioActive ? "true" : "false")}");
    }

    private void OnAutoUnlockRequested()
    {
        var requestId = _state.PendingAutoUnlockRequestId;
        if (requestId is null)
        {
            return;
        }

        // 先读连接状态再读场景，与连接时的写入顺序（先场景、后连接）配套。
        var cpConnected = _cpConnected;
        var scenario = _cpScenario;
        if (cpConnected && scenario != -1 && scenario != 1 && scenario != 2)
        {
            var deniedRequestId = requestId.Value;
            _state.CancelPendingAutoUnlock();
            _outcomes.MarkCompleted(deniedRequestId, false, "not_login_scenario");
            ServiceLog.Write(
                $"[pipe] AUTO_UNLOCK:{deniedRequestId} canceled: not a login scenario (cpus={scenario})");
            return;
        }

        if (SendToCp($"AUTO_UNLOCK:{requestId.Value}"))
        {
            ServiceLog.Write($"[pipe] AUTO_UNLOCK:{requestId.Value} delivered");
        }
        else
        {
            var failedRequestId = requestId.Value;
            _state.CancelPendingAutoUnlock();
            _outcomes.MarkCompleted(failedRequestId, false, "component_not_connected");
            ServiceLog.Write("[pipe] AUTO_UNLOCK canceled: credential provider not connected");
        }

        SendLegacyUnlock();
    }

    private async Task RunCpLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = CreatePipe(_cpPipeName, PipeDirection.InOut, 1, PipeOptions.FirstPipeInstance,
                    systemOnly: !_devMode);
                await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);

                var connection = new CpConnection(pipe);
                lock (_gate)
                {
                    _cpConnection = connection;
                }

                _cpScenario = -1;
                _cpConnected = true;

                ServiceLog.Write("[pipe] credential provider connected");
                SendToCp($"UNLOCK_READY:{(_state.UnlockReady && IsUnlockScenarioActive ? "true" : "false")}");

                var pending = _state.PendingAutoUnlockRequestId;
                if (pending is not null && !SendToCp($"AUTO_UNLOCK:{pending.Value}"))
                {
                    _state.CancelPendingAutoUnlock();
                    _outcomes.FailOutstanding("component_not_connected");
                }

                using var reader = new StreamReader(pipe, Utf8, detectEncodingFromByteOrderMarks: false,
                    bufferSize: 1024, leaveOpen: true);
                var lineReader = new BoundedLineReader(reader, NetworkGuard.MaxProtocolChars);
                while (!ct.IsCancellationRequested)
                {
                    string? line;
                    try
                    {
                        line = await lineReader.ReadLineAsync(ct).ConfigureAwait(false);
                    }
                    catch (InvalidDataException)
                    {
                        break;
                    }

                    if (line is null)
                    {
                        break;
                    }

                    if (string.IsNullOrWhiteSpace(line))
                    {
                        continue;
                    }

                    HandleCpLine(line.Trim());
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                ServiceLog.Write($"[pipe] CP error: {ex.Message}");
                try
                {
                    await Task.Delay(1000, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
            finally
            {
                var wasCurrent = false;
                lock (_gate)
                {
                    if (_cpConnection?.Stream == pipe)
                    {
                        _cpConnection = null;
                        wasCurrent = true;
                    }
                }

                if (wasCurrent)
                {
                    _cpConnected = false;
                    _cpScenario = -1;
                    _state.CancelPendingAutoUnlock();
                    _outcomes.MarkDisconnected("component_disconnected");

                    ServiceLog.Write("[pipe] credential provider disconnected");
                }

                pipe?.Dispose();
            }
        }
    }

    private void HandleCpLine(string line)
    {
        // CP 连接后的首行场景上报。解析失败或不是登录/解锁场景时一律拒绝。
        const string scenarioPrefix = "CP_SCENARIO:";
        if (line.StartsWith(scenarioPrefix, StringComparison.Ordinal))
        {
            var value = line[scenarioPrefix.Length..].Trim();
            var allowed = int.TryParse(value, out var cpus) && (cpus == 1 || cpus == 2);
            _cpScenario = allowed ? cpus : 0;
            ServiceLog.Write($"[pipe] CP_SCENARIO:'{value}' allowed={allowed}");

            var ready = _state.UnlockReady && IsUnlockScenarioActive;
            SendToCp($"UNLOCK_READY:{(ready ? "true" : "false")}");
            return;
        }

        if (line == "PASSWORD_FAILED")
        {
            ServiceLog.Write("[pipe] credential provider reported PASSWORD_FAILED");
            _state.MarkPasswordFailed();
            return;
        }

        const string ackPrefix = "AUTO_UNLOCK_ACK:";
        if (line.StartsWith(ackPrefix, StringComparison.Ordinal)
            && long.TryParse(line[ackPrefix.Length..], out var requestId)
            && requestId > 0)
        {
            var matched = _state.TryAcknowledge(requestId);
            ServiceLog.Write($"[pipe] AUTO_UNLOCK_ACK:{requestId} matched={matched}");
            return;
        }

        const string submittedPrefix = "AUTO_UNLOCK_SUBMITTED:";
        if (line.StartsWith(submittedPrefix, StringComparison.Ordinal)
            && long.TryParse(line[submittedPrefix.Length..], out var submittedRequestId)
            && submittedRequestId > 0)
        {
            _outcomes.MarkSubmitted(submittedRequestId);
            ServiceLog.Write($"[pipe] AUTO_UNLOCK_SUBMITTED:{submittedRequestId}");
            return;
        }

        const string resultPrefix = "UNLOCK_RESULT:";
        if (line.StartsWith(resultPrefix, StringComparison.Ordinal))
        {
            var parts = line[resultPrefix.Length..].Split(':', 2);
            if (parts.Length == 2
                && long.TryParse(parts[0], out var completedRequestId)
                && completedRequestId > 0)
            {
                var result = parts[1].Trim();
                var success = string.Equals(result, "success", StringComparison.OrdinalIgnoreCase);
                _outcomes.MarkCompleted(completedRequestId, success, success ? null : result);
                ServiceLog.Write($"[pipe] UNLOCK_RESULT:{completedRequestId}:{result}");
            }
        }
    }

    private bool SendToCp(string line)
    {
        CpConnection? connection;
        lock (_gate)
        {
            connection = _cpConnection;
        }

        if (connection is null || connection.TryWriteLine(line))
        {
            return connection is not null;
        }

        var cleared = false;
        lock (_gate)
        {
            if (ReferenceEquals(_cpConnection, connection))
            {
                _cpConnection = null;
                cleared = true;
            }
        }

        if (cleared)
        {
            _cpConnected = false;
            _cpScenario = -1;
        }

        connection.Dispose();
        _state.CancelPendingAutoUnlock();
        _outcomes.MarkDisconnected("component_disconnected");

        return false;
    }

    private async Task RunLegacyLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = CreatePipe(_legacyPipeName, PipeDirection.Out,
                    NamedPipeServerStream.MaxAllowedServerInstances, PipeOptions.None, systemOnly: true);
                await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
                lock (_gate)
                {
                    _legacyClients.Add(pipe);
                }

                ServiceLog.Write("[pipe] legacy credential provider connected");
                // 旧版 CP 在管道断开后会自动重连。限制单次连接寿命，
                // 避免 IsConnected 未及时反映断开时永久占用一个管道实例。
                var connectedAt = Environment.TickCount64;
                const long legacyConnectionLifetimeMs = 5 * 60 * 1000;
                while (!ct.IsCancellationRequested
                       && !pipe.SafePipeHandle.IsClosed
                       && pipe.IsConnected
                       && Environment.TickCount64 - connectedAt < legacyConnectionLifetimeMs)
                {
                    await Task.Delay(1000, ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                ServiceLog.Write($"[pipe] legacy error: {ex.Message}");
                try
                {
                    await Task.Delay(1000, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
            finally
            {
                if (pipe is not null)
                {
                    lock (_gate)
                    {
                        _legacyClients.Remove(pipe);
                    }

                    pipe.Dispose();
                }
            }
        }
    }

    private void SendLegacyUnlock()
    {
        NamedPipeServerStream[] clients;
        lock (_gate)
        {
            clients = _legacyClients.ToArray();
        }

        var payload = Encoding.UTF8.GetBytes("UNLOCK\n");
        foreach (var client in clients)
        {
            try
            {
                client.Write(payload, 0, payload.Length);
                client.Flush();
            }
            catch
            {
                lock (_gate)
                {
                    _legacyClients.Remove(client);
                }

                client.Dispose();
            }
        }
    }

    private async Task RunTrayLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            var slotHeld = false;
            try
            {
                await _trayConnectionSlots.WaitAsync(ct).ConfigureAwait(false);
                slotHeld = true;
                pipe = CreateTrayPipe();
                await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
                var connected = pipe;
                pipe = null;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await HandleTrayConnectionAsync(connected, ct).ConfigureAwait(false);
                    }
                    finally
                    {
                        _trayConnectionSlots.Release();
                    }
                }, CancellationToken.None);
                slotHeld = false;
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                ServiceLog.Write($"[pipe] tray accept error: {ex.Message}");
                try
                {
                    await Task.Delay(1000, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
            finally
            {
                pipe?.Dispose();
                if (slotHeld)
                {
                    _trayConnectionSlots.Release();
                }
            }
        }
    }

    private async Task HandleTrayConnectionAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        try
        {
            using var reader = new StreamReader(pipe, Utf8, false, 4096, leaveOpen: true);
            using var writer = new StreamWriter(pipe, Utf8, 4096, leaveOpen: true) { AutoFlush = true };

            var lineReader = new BoundedLineReader(reader, NetworkGuard.MaxProtocolChars);
            string? line;
            try
            {
                line = await NetworkGuard.ReadLineWithIdleTimeoutAsync(lineReader, ct)
                    .ConfigureAwait(false);
            }
            catch (InvalidDataException)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                return;
            }

            string clientIdentity;
            try
            {
                clientIdentity = pipe.GetImpersonationUserName();
            }
            catch
            {
                clientIdentity = "";
            }

            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            var command = root.TryGetProperty("cmd", out var cmdElement)
                ? cmdElement.GetString()
                : null;

            if (!IsTrustedTrayClient(clientIdentity))
            {
                ServiceLog.Write($"[pipe] tray client rejected: '{clientIdentity}'");
                await WriteTrayErrorAsync(writer, "forbidden", "当前会话无权管理电脑钥匙服务")
                    .ConfigureAwait(false);
                return;
            }

            switch (command)
            {
                case "SAVE_CREDENTIAL":
                    await HandleSaveCredentialAsync(writer, root, clientIdentity).ConfigureAwait(false);
                    break;

                case "GET_SNAPSHOT":
                    await WriteTrayJsonAsync(writer, new
                    {
                        @event = "SNAPSHOT",
                        status = BuildStatusResponse(),
                        pairing = _pairing.Current()
                    }).ConfigureAwait(false);
                    break;

                case "GET_STATUS":
                    await WriteTrayJsonAsync(writer, BuildStatusResponse()).ConfigureAwait(false);
                    break;

                case "GET_PAIRING":
                    await WriteTrayJsonAsync(writer, new
                    {
                        @event = "PAIRING",
                        pairing = _pairing.Current()
                    }).ConfigureAwait(false);
                    break;

                case "OPEN_PAIRING":
                {
                    var result = _pairing.OpenWindow(trustedLocal: true);
                    await WriteTrayJsonAsync(writer, new
                    {
                        @event = "PAIRING_MODE",
                        success = result.Ok,
                        expiresAt = result.ExpiresAt,
                        error = result.Error
                    }).ConfigureAwait(false);
                    break;
                }

                case "CLOSE_PAIRING":
                    _pairing.CloseWindow();
                    await WriteTrayJsonAsync(writer, new
                    {
                        @event = "PAIRING_MODE",
                        success = true,
                        expiresAt = (DateTimeOffset?)null,
                        error = ""
                    }).ConfigureAwait(false);
                    break;

                case "LIST_DEVICES":
                    await WriteTrayJsonAsync(writer, new
                    {
                        @event = "DEVICES",
                        devices = _store.Devices
                            .Select(d => new
                            {
                                d.DeviceId,
                                d.Name,
                                d.CreatedAt,
                                d.LastPairedAt,
                                installIdBound = !string.IsNullOrWhiteSpace(d.InstallId)
                            })
                            .ToList()
                    }).ConfigureAwait(false);
                    break;

                case "DELETE_DEVICE":
                {
                    var deviceId = root.TryGetProperty("deviceId", out var idElement)
                        ? idElement.GetString()
                        : null;
                    if (string.IsNullOrWhiteSpace(deviceId))
                    {
                        await WriteTrayErrorAsync(writer, "invalid_request", "缺少 deviceId")
                            .ConfigureAwait(false);
                        break;
                    }

                    bool removed;
                    try
                    {
                        removed = _store.Remove(deviceId);
                    }
                    catch (Exception ex)
                    {
                        ServiceLog.Write($"[pipe] delete device failed: {ex.Message}");
                        await WriteTrayJsonAsync(writer, new
                        {
                            @event = "DEVICE_DELETED",
                            success = false,
                            error = "write_failed"
                        }).ConfigureAwait(false);
                        break;
                    }

                    if (removed)
                    {
                        _state.NotifyBaseStateChanged();
                    }

                    await WriteTrayJsonAsync(writer, new
                    {
                        @event = "DEVICE_DELETED",
                        success = removed,
                        error = removed ? "" : "not_found"
                    }).ConfigureAwait(false);
                    break;
                }

                case "LIST_USB_KEYS":
                    await WriteTrayJsonAsync(writer, new
                    {
                        @event = "USB_KEYS",
                        keys = ListUsbKeys()
                    }).ConfigureAwait(false);
                    break;

                case "CHECK_USB_KEY":
                {
                    var driveRoot = root.TryGetProperty("driveRoot", out var driveElement)
                        ? driveElement.GetString()
                        : null;
                    if (string.IsNullOrWhiteSpace(driveRoot))
                    {
                        await WriteTrayErrorAsync(writer, "invalid_request", "缺少 driveRoot")
                            .ConfigureAwait(false);
                        break;
                    }

                    var result = _enrollment.Check(driveRoot);
                    await WriteTrayJsonAsync(writer, new
                    {
                        @event = "USB_KEY_CHECK",
                        ok = result.Ok,
                        bound = result.Bound,
                        keyId = result.KeyId,
                        name = result.Name,
                        hasTokenFile = result.HasTokenFile,
                        driveLetter = result.DriveLetter,
                        volumeLabel = result.VolumeLabel,
                        error = result.Error
                    }).ConfigureAwait(false);
                    break;
                }

                case "REGISTER_USB_KEY":
                {
                    var driveRoot = root.TryGetProperty("driveRoot", out var driveElement)
                        ? driveElement.GetString()
                        : null;
                    if (string.IsNullOrWhiteSpace(driveRoot))
                    {
                        await WriteTrayErrorAsync(writer, "invalid_request", "缺少 driveRoot")
                            .ConfigureAwait(false);
                        break;
                    }

                    var name = root.TryGetProperty("name", out var nameElement)
                        ? nameElement.GetString()
                        : null;
                    var volume = FindUsbVolumeByRoot(driveRoot);
                    var replaced = volume is not null
                                   && _usbKeys.FindByVolume(volume.VolumeGuid) is not null;

                    UsbKeyRegisterResult result;
                    try
                    {
                        result = _enrollment.Register(driveRoot, name ?? "");
                    }
                    catch (Exception ex)
                    {
                        ServiceLog.Write($"[usb] register failed: {ex.Message}");
                        await WriteTrayJsonAsync(writer, new
                        {
                            @event = "USB_KEY_REGISTERED",
                            success = false,
                            error = "write_failed",
                            key = (object?)null
                        }).ConfigureAwait(false);
                        break;
                    }

                    if (result.Key is null)
                    {
                        await WriteTrayJsonAsync(writer, new
                        {
                            @event = "USB_KEY_REGISTERED",
                            success = false,
                            error = result.Error ?? "register_failed",
                            key = (object?)null
                        }).ConfigureAwait(false);
                        break;
                    }

                    var key = result.Key;
                    ServiceLog.Write(
                        $"[usb] {(replaced ? "replaced" : "enrolled")} key={ShortKeyId(key.KeyId)} " +
                        $"volume={key.VolumeGuid} diskSerialBound={(key.DiskSerialBound ? "true" : "false")}");
                    _state.NotifyBaseStateChanged();

                    var currentVolume = volume
                                        ?? FindUsbVolumeByGuid(SafeEnumerateVolumes(), key.VolumeGuid);
                    await WriteTrayJsonAsync(writer, new
                    {
                        @event = "USB_KEY_REGISTERED",
                        success = true,
                        error = "",
                        key = BuildRegisteredUsbKey(key, currentVolume)
                    }).ConfigureAwait(false);
                    break;
                }

                case "DELETE_USB_KEY":
                {
                    var keyId = root.TryGetProperty("keyId", out var idElement)
                        ? idElement.GetString()
                        : null;
                    if (string.IsNullOrWhiteSpace(keyId))
                    {
                        await WriteTrayErrorAsync(writer, "invalid_request", "缺少 keyId")
                            .ConfigureAwait(false);
                        break;
                    }

                    bool removed;
                    try
                    {
                        removed = _usbKeys.Remove(keyId);
                    }
                    catch (Exception ex)
                    {
                        ServiceLog.Write($"[usb] delete key failed: {ex.Message}");
                        await WriteTrayJsonAsync(writer, new
                        {
                            @event = "USB_KEY_DELETED",
                            success = false,
                            error = "write_failed"
                        }).ConfigureAwait(false);
                        break;
                    }

                    if (removed)
                    {
                        ServiceLog.Write($"[usb] removed key={ShortKeyId(keyId)}");
                        _state.NotifyBaseStateChanged();
                    }

                    await WriteTrayJsonAsync(writer, new
                    {
                        @event = "USB_KEY_DELETED",
                        success = removed,
                        error = removed ? "" : "not_found"
                    }).ConfigureAwait(false);
                    break;
                }

                case "USB_TEST_REPLUG":
                {
                    var watcher = _usbWatcher;
                    if (!_devMode || watcher is null || !watcher.SupportsReplugTest)
                    {
                        await WriteTrayJsonAsync(writer, new
                        {
                            @event = "USB_TEST_REPLUG_RESULT",
                            success = false,
                            error = "not_available"
                        }).ConfigureAwait(false);
                        break;
                    }

                    try
                    {
                        await watcher.ReplugAsync().ConfigureAwait(false);
                        await WriteTrayJsonAsync(writer, new
                        {
                            @event = "USB_TEST_REPLUG_RESULT",
                            success = true,
                            error = ""
                        }).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        ServiceLog.Write($"[usb] replug test failed: {ex.Message}");
                        await WriteTrayJsonAsync(writer, new
                        {
                            @event = "USB_TEST_REPLUG_RESULT",
                            success = false,
                            error = "replug_failed"
                        }).ConfigureAwait(false);
                    }

                    break;
                }

                case "RPC":
                {
                    var request = root.TryGetProperty("request", out var requestElement)
                        ? requestElement.GetString()
                        : null;
                    var handler = _rpcHandler;
                    if (string.IsNullOrWhiteSpace(request) || handler is null)
                    {
                        await WriteTrayErrorAsync(writer, "invalid_request", "RPC 请求无效")
                            .ConfigureAwait(false);
                        break;
                    }

                    string reply;
                    try
                    {
                        reply = handler(request);
                    }
                    catch (Exception ex)
                    {
                        ServiceLog.Write($"[pipe] RPC failed: {ex.Message}");
                        reply = JsonSerializer.Serialize(new
                        {
                            type = "error",
                            payload = new { code = "internal", message = ex.Message }
                        });
                    }

                    await WriteTrayJsonAsync(writer, new
                    {
                        @event = "RPC_RESULT",
                        reply
                    }).ConfigureAwait(false);
                    break;
                }

                default:
                    await WriteTrayErrorAsync(writer, "unknown_command", $"未知命令: {command}")
                        .ConfigureAwait(false);
                    break;
            }

            // 托盘客户端每次请求只读取一条响应，随后关闭连接。
            // 命名管道对端关闭后，如果服务端没有再次读写，IsConnected 可能
            // 一直为 true；在这里等待会让管道、缓冲区和 Task 永久驻留。
        }
        catch (OperationCanceledException)
        {
            // 正常关闭
        }
        catch (JsonException)
        {
            ServiceLog.Write("[pipe] tray connection received bad json");
        }
        catch (Exception ex)
        {
            ServiceLog.Write($"[pipe] tray connection error: {ex.Message}");
        }
        finally
        {
            pipe.Dispose();
        }
    }

    private object BuildStatusResponse()
    {
        var recent = _activity.Snapshot();
        return new
        {
            @event = "STATUS",
            ready = _state.UnlockReady,
            credentialSet = _credentials.IsUsable,
            credentialRejected = _state.CredentialRejected,
            pairedCount = _store.Devices.Count,
            usbKeyCount = _usbKeys.Count,
            credentialProviderConnected = IsCredentialProviderConnected,
            pcName = Environment.MachineName,
            serverVersion = typeof(PipeServer).Assembly.GetName().Version?.ToString(3) ?? "0.0.0",
            protocolVersion = MessageTypes.ProtocolVersion,
            isLocked = IsUnlockScenarioActive,
            lanTcpListening = _lan?.TcpListening ?? false,
            lanUdpListening = _lan?.UdpListening ?? false,
            lanTcpPort = _lan?.TcpPort ?? LanListener.DefaultTcpPort,
            lanUdpPort = _lan?.UdpPort ?? LanListener.DefaultUdpPort,
            lastUnlockMethod = recent.LastUnlockMethod,
            nfcKeyHint = recent.NfcKeyHint,
            nfcLastUsedAt = recent.NfcLastUsedAt,
            devMode = _devMode
        };
    }

    /// <summary>
    /// 托盘列表项：盘符和在位状态在响应时按卷 GUID 实时匹配，存储中不保留过期盘符。
    /// </summary>
    private object[] ListUsbKeys()
    {
        var volumes = SafeEnumerateVolumes();
        return _usbKeys.Keys
            .Select(record => BuildUsbKeyItem(record, FindUsbVolumeByGuid(volumes, record.VolumeGuid)))
            .ToArray();
    }

    private static object BuildUsbKeyItem(UsbKeyRecord record, UsbVolume? volume)
    {
        return new
        {
            keyId = record.KeyId,
            name = record.Name,
            volumeLabel = record.VolumeLabel,
            driveLetter = GetDriveLetter(volume),
            present = volume is not null,
            diskSerialBound = record.DiskSerialBound,
            createdAt = record.CreatedAt,
            lastUsedAt = record.LastUsedAt
        };
    }

    private static object BuildRegisteredUsbKey(UsbKeyRecord record, UsbVolume? volume)
    {
        return new
        {
            keyId = record.KeyId,
            name = record.Name,
            volumeLabel = record.VolumeLabel,
            driveLetter = GetDriveLetter(volume),
            present = volume is not null,
            diskSerialBound = record.DiskSerialBound,
            createdAt = record.CreatedAt,
            lastUsedAt = record.LastUsedAt,
            volumeSerial = record.VolumeSerial
        };
    }

    private static string? GetDriveLetter(UsbVolume? volume)
    {
        return volume?.RootPath.TrimEnd(
            Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar);
    }

    private IReadOnlyList<UsbVolume> SafeEnumerateVolumes()
    {
        try
        {
            return _volumes.Enumerate();
        }
        catch (Exception ex)
        {
            ServiceLog.Write($"[usb] volume enumerate failed: {ex.Message}");
            return Array.Empty<UsbVolume>();
        }
    }

    private static UsbVolume? FindUsbVolumeByGuid(IReadOnlyList<UsbVolume> volumes, string volumeGuid)
    {
        return volumes.FirstOrDefault(volume => string.Equals(
            volume.VolumeGuid,
            volumeGuid,
            StringComparison.OrdinalIgnoreCase));
    }

    private UsbVolume? FindUsbVolumeByRoot(string driveRoot)
    {
        try
        {
            return _volumes.FindByRoot(driveRoot);
        }
        catch
        {
            return null;
        }
    }

    private static string ShortKeyId(string keyId) =>
        keyId.Length <= 8 ? keyId : keyId[..8];

    private async Task HandleSaveCredentialAsync(
        StreamWriter writer,
        JsonElement root,
        string clientIdentity)
    {
        var domain = root.TryGetProperty("domain", out var domainElement)
            ? domainElement.GetString() ?? ""
            : "";
        var username = root.TryGetProperty("username", out var userElement)
            ? userElement.GetString() ?? ""
            : "";
        var password = root.TryGetProperty("password", out var passwordElement)
            ? passwordElement.GetString() ?? ""
            : "";

        var requested = WindowsIdentityUtil.CombineAccount(domain, username);
        var error = "";
        var success = false;

        if (!WindowsIdentityUtil.IdentityMatches(clientIdentity, requested))
        {
            error = CredentialSaveResult.UserMismatch.ToString();
        }
        else if (!WindowsIdentityUtil.VerifyLogon(domain, username, password))
        {
            error = CredentialSaveResult.InvalidPassword.ToString();
        }
        else
        {
            var result = _credentials.SaveVerified(domain, username, password);
            success = result == CredentialSaveResult.Saved;
            error = success ? "" : result.ToString();
            if (success)
            {
                _state.ClearPasswordFailure();
                _state.NotifyBaseStateChanged();
            }
        }

        await WriteTrayJsonAsync(writer, new
        {
            @event = "CREDENTIAL_SAVED",
            success,
            error
        }).ConfigureAwait(false);
    }

    private bool IsTrustedTrayClient(string identity)
    {
        if (_devMode)
        {
            return true;
        }

        var activeSid = WindowsIdentityUtil.GetActiveConsoleUserSid()
                        ?? WindowsIdentityUtil.GetCurrentProcessUserSid();
        return WindowsIdentityUtil.SidMatchesAccount(activeSid, identity);
    }

    private static Task WriteTrayJsonAsync(StreamWriter writer, object value)
        => writer.WriteLineAsync(JsonSerializer.Serialize(value));

    private static Task WriteTrayErrorAsync(StreamWriter writer, string code, string message)
        => WriteTrayJsonAsync(writer, new { @event = "ERROR", code, message });

    private static NamedPipeServerStream CreatePipe(string name, PipeDirection direction, int maxInstances,
        PipeOptions extraOptions, bool systemOnly)
    {
        var security = new PipeSecurity();
        AddServiceAccountFullControl(security);
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Allow));

        if (!systemOnly)
        {
            security.AddAccessRule(new PipeAccessRule(
                new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
                PipeAccessRights.ReadWrite,
                AccessControlType.Allow));
        }

        return NamedPipeServerStreamAcl.Create(
            name,
            direction,
            maxInstances,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | extraOptions,
            4096,
            4096,
            security);
    }

    private NamedPipeServerStream CreateTrayPipe()
    {
        var security = new PipeSecurity();
        AddServiceAccountFullControl(security);
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
            // 生产环境由 SYSTEM 创建实例；开发模式需要允许当前用户继续创建实例。
            _devMode ? PipeAccessRights.FullControl : PipeAccessRights.ReadWrite,
            AccessControlType.Allow));

        return NamedPipeServerStreamAcl.Create(
            _trayPipeName,
            PipeDirection.InOut,
            NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous,
            4096,
            4096,
            security);
    }

    private static void AddServiceAccountFullControl(PipeSecurity security)
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var sid = identity.User;
            if (sid is null
                || sid.IsWellKnown(WellKnownSidType.LocalSystemSid)
                || sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid))
            {
                return;
            }

            security.AddAccessRule(new PipeAccessRule(
                sid, PipeAccessRights.FullControl, AccessControlType.Allow));
        }
        catch
        {
            // 获取当前账号失败时保留默认 ACL
        }
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _cpConnected = false;
        _cpScenario = -1;
        lock (_gate)
        {
            _cpConnection?.Dispose();
            _cpConnection = null;
            foreach (var client in _legacyClients)
            {
                client.Dispose();
            }

            _legacyClients.Clear();
        }

        var tasks = new[] { _cpLoop, _trayLoop, _legacyLoop }
            .Where(t => t is not null)
            .Cast<Task>()
            .ToArray();
        if (tasks.Length > 0)
        {
            try
            {
                await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
            }
            catch
            {
                // 停止超时不阻塞服务退出
            }
        }

        _cts.Dispose();
    }

    private sealed class CpConnection : IDisposable
    {
        private readonly object _writeGate = new();

        public CpConnection(NamedPipeServerStream stream) => Stream = stream;

        public NamedPipeServerStream Stream { get; }

        public bool TryWriteLine(string line)
        {
            var payload = Utf8.GetBytes(line + "\n");
            lock (_writeGate)
            {
                try
                {
                    Stream.Write(payload, 0, payload.Length);
                    Stream.Flush();
                    return true;
                }
                catch
                {
                    return false;
                }
            }
        }

        public void Dispose()
        {
            try
            {
                Stream.Dispose();
            }
            catch
            {
                // 忽略关闭异常
            }
        }
    }
}
