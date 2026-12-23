# U 盘卷变更事件触发设计

- 日期：2026-12-23
- 状态：已确认
- 范围：`BandKeyService` 的 `UsbKeyWatcher` 触发方式；托盘、凭据提供程序、Android 不改
- 结论：用 Windows 卷设备接口通知替代常驻 2 秒轮询，空闲时不再访问可移动卷

## 1. 意图

1.10.1 的 `UsbKeyWatcher` 用 `PeriodicTimer` 每 2 秒调用 `DriveInfo.GetDrives()`，并对
`DriveType.Removable` 的卷访问 `IsReady`（.NET 实现为 `Directory.Exists(盘符根)`）。
该循环常驻运行，不区分是否锁屏、是否绑定过钥匙，会持续唤醒插着的 U 盘并使其难以进入
空闲低功耗状态。本改动改为由系统卷到达/移除通知驱动，正常空闲时对可移动卷零访问。

## 2. 目标与非目标

### 目标

- 空闲时（无卷变更事件）不枚举可移动卷、不访问 U 盘。
- 锁屏/登录界面插入已绑定 U 盘仍触发一次自动解锁；其余既有语义全部保留：
  一次插入只触发一次、开机/重启在位的卷不触发、非解锁场景消费、瞬时失败 10 秒重试窗口、
  单次探测 2 秒超时、同轮多卷只触发一个请求。
- 插入响应不慢于原来的 2 秒轮询模型。

### 非目标

- 不改 `IUsbVolumeSource` 的卷枚举/校验逻辑与令牌格式。
- 不改托盘“U 盘钥匙…”对话框按需调用 `LIST_USB_KEYS` 的行为。
- 不新增用户可配置项。

## 3. 约束

- 服务运行在 Session 0（LocalSystem），不能依赖交互桌面、WinRT `DeviceWatcher` 或
  顶层窗口广播（`DBT_DEVTYP_VOLUME`）。
- 不阻塞 `Start()`：启动枚举可能被故障设备卡住。
- 现有测试无单元测试框架，用例位于 `tools/UsbKeyProbe/Program.cs`，集成测试为
  `tools/usb_key_test.ps1`。假时钟 `ManualTimeProvider` 未重写 `CreateTimer`。

## 4. 方案选择

| 方案 | 做法 | 取舍 |
|------|------|------|
| A（采用） | `CM_Register_Notification` + `GUID_DEVINTERFACE_VOLUME` | 服务可用，无需窗口和消息循环；Win8+；回调在系统线程池线程；`CfgMgr32.dll` 直接 P/Invoke |
| B | 隐藏 message-only 窗口 + `RegisterDeviceNotificationW` | 需要自建窗口类、消息循环线程与 user32 多组 P/Invoke，服务场景更易出错 |
| C | WMI `Win32_VolumeChangeEvent` | 引入 `System.Management` 依赖，WMI 服务异常时不可用，事件延迟大 |
| D | 保留轮询但降低频率 | 仍有空闲 U 盘访问，不解决发烫根因 |

选 A：API 为服务场景设计（无需窗口），回调签名直接给出 `Action`
（0 到达 / 1 移除），实现面最小。注册失败（非 Win8+ 或异常）时回退到 2 秒
`PollingUsbVolumeChangeNotifier`，记录 `[usb]` 日志，保证功能不丢。

## 5. 设计

### 5.1 通知抽象

```csharp
public interface IUsbVolumeChangeNotifier : IDisposable
{
    Task WaitForChangeAsync(CancellationToken cancellationToken);
}
```

- `WindowsUsbVolumeChangeNotifier`：注册 `CM_NOTIFY_FILTER_TYPE_DEVICEINTERFACE`
  （`GUID_DEVINTERFACE_VOLUME = 53f5630d-b6bf-11d0-94f2-00a0c91efb8b`）。回调把事件写入
  容量为 1 的 `Channel<bool>`（`DropWrite`），多次通知合并为一次待处理信号。
  `WaitForChangeAsync` 读取该通道。注册返回非 `CR_SUCCESS` 抛
  `InvalidOperationException`；回调委托保存在字段中防止 GC。
- `PollingUsbVolumeChangeNotifier(TimeSpan interval)`：仅作注册失败回退，每 `interval`
  返回一次。
- `SilentUsbVolumeChangeNotifier`：仅给 `--dev --usb-test-root` 的合成卷源使用，
  永不返回，改由 `USB_TEST_REPLUG` → `ReplugAsync()` 触发。

`UsbKeyWatcher` 构造函数新增必填参数 `IUsbVolumeChangeNotifier notifier`，并在
`DisposeAsync` 中释放它。`Program.cs` 选择实现：合成卷源用 `Silent`；否则尝试
`Windows`，失败记录日志并回退 `Polling(2s)`。

### 5.2 事件循环

`UsbKeyWatcher` 自身维护内部唤醒通道 `_wake`（容量 1，`DropWrite`）：
一个泵任务循环等待 `notifier.WaitForChangeAsync` 并写入 `_wake`；`ReplugAsync()`
在完成首轮 `TickAsync` 后也写入 `_wake`，让主循环继续收敛在途探测结果。

主循环（`RunLoopAsync`）：

1. 启动后**先完成 Seed**（枚举在后台任务中，`Start()` 立即返回）；失败时每
   `RetryInterval` 重试，成功前不处理任何事件，避免把启动已在位的卷当成新插入。
2. 等待 `_wake` 信号。
3. 处理一次变更（`HandleChangeAsync`）：
   - 等待 `EventDebounce`（默认 150ms）合并一次插拔产生的多条通知；
   - 记录当前 `_present` 快照，执行一轮 `TickAsync`（`TryTickAsync` 捕获异常记录
     `[usb] tick failed:`，循环不退出）；
   - 若 `_present` 未变化，按 `SettleDelays`（默认 250ms、500ms、1s、2s、4s）依次
     等待并追加 `TickAsync`，覆盖卷挂载、盘符分配、`IsReady` 抖动和移除的两轮确认；
     一旦 `_present` 变化立即结束稳定化阶段（新卷已进入状态机）；
   - 只要还有未结算工作（`_probes` 非空，或 `_present` 中存在未消费卷），每
     `RetryInterval` 执行一次 `TickAsync`，直到结果消费或重试窗口到期；
     该阶段与旧 2 秒轮询的探测收集/重试节奏一致。
4. 回到第 2 步等待下一次事件。

`UsbKeyWatcherOptions` 第一参数 `PollInterval` 更名为 `RetryInterval`（仍为 2 秒，
用于 Seed 重试、待结算工作轮询、瞬时失败重试节奏）；新增 init 属性
`EventDebounce` 与 `SettleDelays`（默认值见上），测试可缩短。`ProbeTimeout`（2 秒）与
`RetryWindow`（10 秒）不变。

### 5.3 保留的语义与边界

- **一次插入只触发一次**：仍由 `_present`/`_consumed`/`_probes`/`_discoveredRound` 状态机
  保证；事件只改变“何时 Tick”。
- **移除确认**：移除通知后的稳定化第二次 Tick 使 `_missingRounds` 达到 2，卷被移除，
  之后重插才可再次触发。
- **非解锁场景**：到达事件触发首轮 Tick 时 `Precheck` 以 `not_locked` 等方法消费卷且不
  探测；之后锁屏不会补触发。
- **慢盘**：到达事件后最多约 8 秒稳定化枚举；期间卷一旦就绪即被状态机接管并进入待结算
  轮询（探测 + 10 秒重试窗口）。超出稳定化窗口仍未就绪的盘视为未插入，需重新插拔（原
  2 秒轮询模型允许更晚就绪，这是本方案的有意取舍）。
- **回退**：通知注册失败时恢复 2 秒轮询，行为与原版一致。

## 6. 测试

`tools/UsbKeyProbe/Program.cs` 新增/调整：

- `notifier-windows-smoke`：注册并释放 `WindowsUsbVolumeChangeNotifier`，取消等待可退出。
- `watcher-event-idle-no-enumerate`：`Start()` 后无事件时只有 Seed 一次枚举，随后不再
  枚举、不探测。
- `watcher-event-arrival`：事件唤醒后探测并触发一次，继续无事件不再枚举。
- `watcher-event-arrival-settle`：通知先到、卷晚一轮枚举才可见时，稳定化 Tick 捕获并触发。
- `watcher-event-removal-replug`：拔出通知经稳定化 Tick 确认移除，重插事件再次触发。
- 更新 `watcher-start-nonblocking`、`watcher-seed-failure-conservative`：把“定时器自动再
  Tick”改为“事件唤醒”，并断言 Seed 失败按 `RetryInterval` 重试且不触发。

集成测试 `tools/usb_key_test.ps1` 不改，`USB_TEST_REPLUG` 经 `ReplugAsync` 唤醒主循环
完成探测结果收敛。

## 7. 文档

同步 `docs/usb-key.md`、`docs/architecture.md`、`docs/protocol.md`
（`USB_TEST_REPLUG` 描述）与 `docs/release-notes.md`。
