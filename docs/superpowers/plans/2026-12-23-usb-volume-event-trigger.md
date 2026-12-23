# U 盘卷变更事件触发实现计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** `UsbKeyWatcher` 由常驻 2 秒轮询改为 Windows 卷设备接口通知驱动，空闲时零卷访问。

**Architecture:** 新增 `IUsbVolumeChangeNotifier`（`CM_Register_Notification` + `GUID_DEVINTERFACE_VOLUME` 的 Windows 实现、轮询回退、合成卷源用静默实现）。`UsbKeyWatcher` 用内部唤醒通道合并通知与 `ReplugAsync`，收到事件后经防抖、稳定化枚举、待结算轮询驱动既有 `TickAsync` 状态机；`TickAsync` 与插入语义不变。

**Tech Stack:** .NET 10、`CfgMgr32.dll` P/Invoke、`System.Threading.Channels`、现有 `tools/UsbKeyProbe` 控制台测试与 `tools/usb_key_test.ps1`。

**Spec:** `docs/superpowers/specs/2026-12-23-usb-volume-event-trigger-design.md`

## Global Constraints

- 不改变协议 JSON 字段与令牌格式；不改托盘与凭据提供程序。
- 中文注释/日志；四空格缩进；C# nullable + implicit usings；`PascalCase` 类型、`_camelCase` 私有字段。
- 服务 `Start()` 不得阻塞；`TickAsync` 的单枚举任务复用、异步探测、超时放弃语义保持。
- 测试命令从 `bandkey/` 运行：
  - `& $dotnet build windows\BandKeyService\BandKeyService.csproj -c Release`
  - `& $dotnet run --project tools\UsbKeyProbe\UsbKeyProbe.csproj -c Release --nologo`
  - `powershell -ExecutionPolicy Bypass -File tools\usb_key_test.ps1`
- 不提交 git（用户未要求）。

## Review Focus

- 通知先到、卷晚就绪：到达后稳定化 Tick 必须捕获晚可见的卷，否则插入无反应。
- 拔出后重插：移除通知必须让 `_missingRounds` 收敛到移除，重插才能再次触发。
- 非解锁场景插入后锁屏：不得补触发。
- 瞬时读取失败：待结算轮询在 10 秒窗口内按 `RetryInterval` 重试并在窗口后消费。
- 通知注册失败：回退 2 秒轮询，服务不崩溃。

---

### Task 1: 通知抽象与 Windows 实现

**Files:**
- Create: `windows/BandKeyService/UsbVolumeChangeNotifier.cs`
- Test: `tools/UsbKeyProbe/Program.cs`

**Interfaces:**
- Produces: `public interface IUsbVolumeChangeNotifier : IDisposable { Task WaitForChangeAsync(CancellationToken cancellationToken); }`
- Produces: `[SupportedOSPlatform("windows")] public sealed class WindowsUsbVolumeChangeNotifier : IUsbVolumeChangeNotifier`
- Produces: `public sealed class PollingUsbVolumeChangeNotifier : IUsbVolumeChangeNotifier`，构造 `(TimeSpan interval)`
- Produces: `public sealed class SilentUsbVolumeChangeNotifier : IUsbVolumeChangeNotifier`

- [x] **Step 1: 写失败测试**

在 `tools/UsbKeyProbe/Program.cs` 的 `windows-source-smoke` 后加入：

```csharp
Run("notifier-windows-smoke", () => {
    using var notifier = new WindowsUsbVolumeChangeNotifier();
    using var cts = new CancellationTokenSource(50);
    var canceled = false;
    try
    {
        notifier.WaitForChangeAsync(cts.Token).GetAwaiter().GetResult();
    }
    catch (OperationCanceledException)
    {
        canceled = true;
    }
    Assert(canceled, "wait was not canceled");
    using var silent = new SilentUsbVolumeChangeNotifier();
    using var cts2 = new CancellationTokenSource(30);
    var silentCanceled = false;
    try { silent.WaitForChangeAsync(cts2.Token).GetAwaiter().GetResult(); }
    catch (OperationCanceledException) { silentCanceled = true; }
    Assert(silentCanceled, "silent wait was not canceled");
    using var polling = new PollingUsbVolumeChangeNotifier(TimeSpan.FromMilliseconds(10));
    var watch = System.Diagnostics.Stopwatch.StartNew();
    polling.WaitForChangeAsync(CancellationToken.None).GetAwaiter().GetResult();
    Assert(watch.ElapsedMilliseconds >= 5, "polling returned too early");
});
```

- [x] **Step 2: 运行测试确认编译失败**

Run: `& $dotnet run --project tools\UsbKeyProbe\UsbKeyProbe.csproj -c Release --nologo`
Expected: 编译错误，提示 `WindowsUsbVolumeChangeNotifier` / `SilentUsbVolumeChangeNotifier` / `PollingUsbVolumeChangeNotifier` 不存在。

- [x] **Step 3: 实现通知类型**

`UsbVolumeChangeNotifier.cs` 要点：

- `WindowsUsbVolumeChangeNotifier` 构造时 `CM_Register_Notification`，过滤器
  `CM_NOTIFY_FILTER { cbSize = (uint)Marshal.SizeOf<CMNotifyFilter>(), FilterType = 0 (DEVICEINTERFACE), ClassGuid = new Guid("53f5630d-b6bf-11d0-94f2-00a0c91efb8b") }`；
  返回码非 0 抛 `InvalidOperationException($"CM_Register_Notification failed: {cr}")`。
- 回调委托 `[UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate uint CMNotifyCallback(IntPtr hNotify, IntPtr context, uint action, IntPtr eventData, uint eventDataSize)`，
  保存在实例字段；`action` 为 `0`（到达）或 `1`（移除）时向
  容量 1 的 `Channel<bool>`（`SingleReader = true`, `FullMode = DropWrite`）`TryWrite(true)`，回调返回 `0`。
- `WaitForChangeAsync`：`await _changes.Reader.ReadAsync(cancellationToken)`。
- `Dispose`：幂等；`CM_Unregister_Notification(_registration)` 后置零，`_changes.Writer.TryComplete()`。
- P/Invoke：`[DllImport("cfgmgr32.dll")] static extern uint CM_Register_Notification(ref CMNotifyFilter pFilter, IntPtr pContext, CMNotifyCallback pCallback, out IntPtr pNotifyContext);`
  与 `CM_Unregister_Notification(IntPtr NotifyContext)`。
- `PollingUsbVolumeChangeNotifier`：`await Task.Delay(_interval, cancellationToken)`。
- `SilentUsbVolumeChangeNotifier`：`await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken)`，`Dispose` 空实现。
- 文件顶部 `using System.Runtime.InteropServices; using System.Runtime.Versioning; using System.Threading.Channels;`。

- [x] **Step 4: 运行测试确认通过**

Run: `& $dotnet run --project tools\UsbKeyProbe\UsbKeyProbe.csproj -c Release --nologo`
Expected: `UsbKeyProbe: PASS`（含 `notifier-windows-smoke: PASS`）。

### Task 2: 事件驱动的 Watcher 循环

**Files:**
- Modify: `windows/BandKeyService/UsbKeyWatcher.cs`
- Modify: `windows/BandKeyService/Program.cs:83-93`
- Test: `tools/UsbKeyProbe/Program.cs`

**Interfaces:**
- Consumes: Task 1 的 `IUsbVolumeChangeNotifier` 与三种实现。
- Produces: `UsbKeyWatcherOptions(TimeSpan RetryInterval, TimeSpan ProbeTimeout, TimeSpan RetryWindow)`，init 属性 `EventDebounce`（默认 150ms）、`SettleDelays`（默认 250ms/500ms/1s/2s/4s）。
- Produces: `UsbKeyWatcher` 构造函数在 `outcomes` 之后新增第 9 个参数 `IUsbVolumeChangeNotifier notifier`（其后仍为 `options = null, time = null`）；`DisposeAsync` 释放 notifier。

- [x] **Step 1: 写失败测试（更新测试辅助与新增事件用例）**

在 `tools/UsbKeyProbe/Program.cs`：

1. `NewWatcher` 增加可选参数 `IUsbVolumeChangeNotifier? notifier = null`，传入
   `notifier ?? new ManualVolumeChangeNotifier()` 作为第 9 个实参；新增测试类：

```csharp
sealed class ManualVolumeChangeNotifier : IUsbVolumeChangeNotifier
{
    private readonly Channel<bool> _changes = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1) { SingleReader = true, FullMode = BoundedChannelFullMode.DropWrite });
    public void Notify() => _changes.Writer.TryWrite(true);
    public Task WaitForChangeAsync(CancellationToken cancellationToken)
        => _changes.Reader.ReadAsync(cancellationToken).AsTask();
    public void Dispose() => _changes.Writer.TryComplete();
}
```

2. 新增用例（`System.Threading.Channels` 需 using）：

```csharp
Run("watcher-event-idle-no-enumerate", () => {
    var guid = VolumeGuid(601);
    var record = MakeRecord(HexId(601), guid);
    var source = new MutableVolumeSource(guid, NewVolumeRoot());
    var notifier = new ManualVolumeChangeNotifier();
    var probe = new FakeProbe(_ => UsbKeyProbeResult.Matched(record));
    var auto = new AutoUnlockState(() => true);
    var options = FastEventOptions();
    var watcher = NewWatcher(
        source, probe, StoreWith(record), auto, new FakeGate { IsUnlockScenarioActive = true },
        () => true, new UnlockActivityState(), new UnlockOutcomeStore(), new ManualTimeProvider(),
        options, notifier);
    watcher.Start();
    try
    {
        WaitUntil(() => source.EnumerateCalls >= 1, "seed enumerate missing");
        Thread.Sleep(250);
        Assert(source.EnumerateCalls == 1, "idle enumerations " + source.EnumerateCalls);
        Assert(probe.Calls == 0, "startup volume probed");
    }
    finally { DisposeWatcher(watcher); }
});

Run("watcher-event-arrival", () => {
    var guidA = VolumeGuid(602);
    var record = MakeRecord(HexId(602), guidA);
    var source = new MutableVolumeSource(guidA, NewVolumeRoot());
    source.Detach();
    var notifier = new ManualVolumeChangeNotifier();
    var probe = new FakeProbe(_ => UsbKeyProbeResult.Matched(record));
    var auto = new AutoUnlockState(() => true);
    var watcher = NewWatcher(
        source, probe, StoreWith(record), auto, new FakeGate { IsUnlockScenarioActive = true },
        () => true, new UnlockActivityState(), new UnlockOutcomeStore(), new ManualTimeProvider(),
        FastEventOptions(), notifier);
    var requests = 0;
    auto.AutoUnlockRequested += () => requests++;
    watcher.Start();
    try
    {
        WaitUntil(() => source.EnumerateCalls >= 1, "seed enumerate missing");
        Thread.Sleep(150);
        Assert(source.EnumerateCalls == 1, "idle enumerations before event " + source.EnumerateCalls);
        source.Attach(guidA, NewVolumeRoot());
        notifier.Notify();
        WaitUntil(() => requests >= 1, "event arrival did not trigger");
        Assert(requests == 1, "requests " + requests);
        var settled = source.EnumerateCalls;
        Thread.Sleep(250);
        Assert(source.EnumerateCalls == settled, "enumerated without new event " + source.EnumerateCalls);
    }
    finally { DisposeWatcher(watcher); }
});

Run("watcher-event-arrival-settle", () => {
    var guid = VolumeGuid(603);
    var record = MakeRecord(HexId(603), guid);
    var source = new MutableVolumeSource(guid, NewVolumeRoot());
    source.Detach();
    var notifier = new ManualVolumeChangeNotifier();
    var probe = new FakeProbe(_ => UsbKeyProbeResult.Matched(record));
    var auto = new AutoUnlockState(() => true);
    var options = FastEventOptions(settle: new[]
    {
        TimeSpan.FromMilliseconds(80), TimeSpan.FromMilliseconds(80), TimeSpan.FromMilliseconds(80),
        TimeSpan.FromMilliseconds(80), TimeSpan.FromMilliseconds(80), TimeSpan.FromMilliseconds(80)
    });
    var watcher = NewWatcher(
        source, probe, StoreWith(record), auto, new FakeGate { IsUnlockScenarioActive = true },
        () => true, new UnlockActivityState(), new UnlockOutcomeStore(), new ManualTimeProvider(),
        options, notifier);
    var requests = 0;
    auto.AutoUnlockRequested += () => requests++;
    watcher.Start();
    try
    {
        WaitUntil(() => source.EnumerateCalls >= 1, "seed enumerate missing");
        notifier.Notify();
        Thread.Sleep(30);
        source.Attach(guid, NewVolumeRoot());
        WaitUntil(() => requests >= 1, "late volume not caught by settle ticks");
        Assert(requests == 1, "requests " + requests);
    }
    finally { DisposeWatcher(watcher); }
});

Run("watcher-event-removal-replug", () => {
    var guid = VolumeGuid(604);
    var record = MakeRecord(HexId(604), guid);
    var source = new MutableVolumeSource(guid, NewVolumeRoot());
    source.Detach();
    var notifier = new ManualVolumeChangeNotifier();
    var probe = new FakeProbe(_ => UsbKeyProbeResult.Matched(record));
    var auto = new AutoUnlockState(() => true);
    var watcher = NewWatcher(
        source, probe, StoreWith(record), auto, new FakeGate { IsUnlockScenarioActive = true },
        () => true, new UnlockActivityState(), new UnlockOutcomeStore(), new ManualTimeProvider(),
        FastEventOptions(), notifier);
    var requests = 0;
    auto.AutoUnlockRequested += () => requests++;
    watcher.Start();
    try
    {
        WaitUntil(() => source.EnumerateCalls >= 1, "seed enumerate missing");
        source.Attach(guid, NewVolumeRoot());
        notifier.Notify();
        WaitUntil(() => requests >= 1, "first insertion " + requests);
        auto.TryAcknowledge(auto.PendingAutoUnlockRequestId!.Value);
        source.Detach();
        notifier.Notify();
        Thread.Sleep(300);
        source.Attach(guid, NewVolumeRoot());
        notifier.Notify();
        WaitUntil(() => requests >= 2, "replug after removal " + requests);
        Assert(requests == 2, "requests " + requests);
    }
    finally { DisposeWatcher(watcher); }
});
```

3. 新增测试辅助：

```csharp
UsbKeyWatcherOptions FastEventOptions(TimeSpan[]? settle = null) =>
    new(TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(10))
    {
        EventDebounce = TimeSpan.FromMilliseconds(10),
        SettleDelays = settle ?? new[] { TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(20) }
    };

void WaitUntil(Func<bool> done, string detail, int timeoutMs = 5000)
{
    var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
    while (DateTime.UtcNow < deadline)
    {
        if (done()) { return; }
        Thread.Sleep(10);
    }
    throw new Exception(detail);
}
```

- [x] **Step 2: 运行测试确认失败**

Run: `& $dotnet run --project tools\UsbKeyProbe\UsbKeyProbe.csproj -c Release --nologo`
Expected: 编译失败（`ManualVolumeChangeNotifier` 接口不存在 / `UsbKeyWatcher` 参数不匹配）。

- [x] **Step 3: 实现 Watcher 改动**

`UsbKeyWatcher.cs`：

- `UsbKeyWatcherOptions` 第一参数改名 `RetryInterval`，`Default` 仍为 2s/2s/10s；加 init
  属性 `EventDebounce`（150ms）与 `SettleDelays`（250ms、500ms、1s、2s、4s）。
- 字段：`private readonly IUsbVolumeChangeNotifier _notifier;`、
  `private readonly Channel<bool> _wake = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { SingleReader = true, FullMode = BoundedChannelFullMode.DropWrite });`
  （需 `using System.Threading.Channels;`）。
- 构造函数加 `IUsbVolumeChangeNotifier notifier`（`ArgumentNullException` 校验）并赋字段。
- `ReplugAsync`：清空状态、`await TickAsync()` 后 `_wake.Writer.TryWrite(true);`。
- `RunLoopAsync`：
  1. 启动泵任务 `PumpNotificationsAsync(token)`：循环
     `await _notifier.WaitForChangeAsync(token); _wake.Writer.TryWrite(true);`；
  2. Seed 重试：`while (!await TrySeedAsync(token)) await Task.Delay(_options.RetryInterval, _time, token);`
  3. `while (await _wake.Reader.WaitToReadAsync(token)) { while (_wake.Reader.TryRead(out _)) { } await HandleChangeAsync(token); }`
  4. 外层 `try/catch`：`OperationCanceledException when token.IsCancellationRequested` 静默；其他异常记录
     `[usb] watcher loop failed: {ex.Message}`；`finally` 等待泵任务吞掉取消。
- `HandleChangeAsync(token)`：
  ```csharp
  await Task.Delay(_options.EventDebounce, _time, token).ConfigureAwait(false);
  var snapshot = SnapshotPresent();
  await TryTickAsync(token).ConfigureAwait(false);
  foreach (var delay in _options.SettleDelays)
  {
      if (PresentChanged(snapshot)) break;
      await Task.Delay(delay, _time, token).ConfigureAwait(false);
      await TryTickAsync(token).ConfigureAwait(false);
  }
  while (HasPendingWork() && !token.IsCancellationRequested)
  {
      await Task.Delay(_options.RetryInterval, _time, token).ConfigureAwait(false);
      await TryTickAsync(token).ConfigureAwait(false);
  }
  ```
- `TryTickAsync`：捕获除取消外的异常并写日志 `[usb] tick failed: {ex.Message}`。
- `SnapshotPresent()` 在 `_gate` 内复制 `_present` 为 `HashSet<string>(OrdinalIgnoreCase)`；
  `PresentChanged(snapshot)` 在 `_gate` 内返回 `!_present.SetEquals(snapshot)`；
  `HasPendingWork()` 在 `_gate` 内：`_probes.Count > 0` 或存在未消费的 `_present` 卷。
- `DisposeAsync`：取消并等待循环（原逻辑）后 `_wake.Writer.TryComplete(); _notifier.Dispose();`，
  再释放 `_cts` 与 `_tickGate`。
- 删除 `PeriodicTimer` 用法；`Seed()`、`TickAsync`、其余状态机不变。

`Program.cs`：构造 notifier（合成卷源用 `SilentUsbVolumeChangeNotifier`；否则尝试
`WindowsUsbVolumeChangeNotifier`，异常时 `ServiceLog.Write($"[usb] volume notification unavailable, falling back to polling: {ex.Message}")`
并用 `new PollingUsbVolumeChangeNotifier(TimeSpan.FromSeconds(2))`），作为新参数传给
`new UsbKeyWatcher(...)`。

- [x] **Step 4: 更新 Start 相关旧用例**

- `watcher-start-nonblocking`：保持 `EnumerateGate` 阻塞与 `Start()` 2 秒内返回断言；放行后
  断言无自动触发/探测；随后 `source.Attach` 新卷并 `notifier.Notify()`，`WaitUntil` 枚举次数
  达到 2，且仍不触发（因为该卷是 Seed 后新增但需解释：Seed 在放行后阻塞中完成，已包含原卷；
  新增卷应触发）——实现时按真实语义写断言：放行 gate 后 `WaitUntil(() => source.EnumerateCalls >= 1)`，
  等待 150ms 断言 `requests == 0 && probe.Calls == 0 && source.EnumerateCalls == 1`（无空闲轮询），
  再 `source.Attach(VolumeGuid(551), NewVolumeRoot())` + `notifier.Notify()`，
  `WaitUntil(() => source.EnumerateCalls >= 2)` 并断言旧卷未被探测。
- `watcher-seed-failure-conservative`：WaitUntil `source.EnumerateCalls >= 2` 改成等待 Seed
  成功（`FailEnumerations = 1` 后第二次枚举成功），等待 250ms 断言 `source.EnumerateCalls == 2`、
  `requests == 0`、`probe.Calls == 0`。

- [x] **Step 5: 运行测试确认通过**

Run: `& $dotnet run --project tools\UsbKeyProbe\UsbKeyProbe.csproj -c Release --nologo`
Expected: 全部 PASS。

### Task 3: 构建、集成测试与文档

**Files:**
- Modify: `docs/usb-key.md`、`docs/architecture.md`、`docs/protocol.md`、`docs/release-notes.md`

- [x] **Step 1: 构建服务**

Run: `& $dotnet build windows\BandKeyService\BandKeyService.csproj -c Release`
Expected: 0 警告 0 错误（允许既有告警数量不增加）。

- [x] **Step 2: 运行集成测试与安全回归**

Run: `powershell -ExecutionPolicy Bypass -File tools\usb_key_test.ps1`
Expected: `usb_key_test: PASS`。
Run: `python tools\security_regression_test.py`
Expected: PASS。

- [x] **Step 3: 更新文档**

- `docs/usb-key.md`“插入策略”：改为事件驱动描述（订阅卷到达/移除通知，空闲不枚举；事件后
  稳定化枚举约 8 秒；待结算轮询 2 秒；通知不可用时回退 2 秒轮询）。
- `docs/architecture.md` 组件表与解锁时序：`UsbKeyWatcher` 描述改为“监听卷到达/移除通知，
  校验令牌与卷标识……”。
- `docs/protocol.md`：`USB_TEST_REPLUG` 描述“立即轮询”改为“立即检测一轮并唤醒事件循环”。
- `docs/release-notes.md`：当前版本条目补充“U 盘检测改为卷事件触发，空闲时不再轮询可移动卷”。
