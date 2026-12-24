# 风险与改进处理设计

> 日期：2026-12-24 · 适用版本：`1.11.0` 之后（不改变版本号） · 状态：待实施

## 背景与目标

上一轮项目分析识别出 8 项风险/改进。经确认，本轮处理其中可落地的 3 组代码改动；
架构性限制（明文通道、U 盘静态持有型凭据、双端 UI 平行维护）保留现状，仅维持文档
披露。

### 本轮范围

1. `unlock_status` 绑定发起设备身份（明文 `deviceId`，不引入签名，不升协议版本）。
2. 解锁 nonce 重放缓存持久化到数据目录，服务重启后仍能拒绝重放。
3. `build-release.ps1` 增加发布前防 `--dev` 误发布检查。
4. 新增 xUnit 单元测试项目并接入 CI。
5. 将 Android `MainActivity.kt` 按职责拆分为 8 个同包文件（纯移动，不改行为）。

### 非目标

- 不引入 TLS / 传输层加密。
- 不重构 U 盘钥匙凭据模型。
- 不改变解锁验签算法、重放时间窗（±120 秒）与 nonce TTL（5 分钟）。
- 不修改协议版本号（保持 v3）。

## 方案与决策

### 1. `unlock_status` 绑定 `deviceId`

**备选**：A) 签名状态查询并升级协议 v4（更强，但旧手机不可查询）；B) 明文
`deviceId` 绑定（改动小、保持 v3）。**已选 B**。

设计：

- `Messages.cs`：`UnlockStatusRequest(long RequestId, string? DeviceId)`；响应不变。
- `UnlockOutcomeStore`：`Entry` 增加 `DeviceId`；`MarkAccepted(long requestId, string? deviceId)`
  记录归属；新增 `SnapshotFor(long requestId, string? deviceId)`：
  - 记录不存在或记录 `DeviceId` 为空（如 U 盘触发）或与请求不一致 → 返回 `null`
    （由路由层统一返回 `state=unknown, error=unknown_request`，不暴露记录是否存在）；
  - 一致则返回快照。
- `MessageRouter.Handle` 的 `unlock_status` 分支：
  - 缺少 `deviceId` → `Error("bad_request", "缺少 deviceId")`；
  - 否则使用 `SnapshotFor(requestId, deviceId.Trim())`，其余逻辑不变。
- 调用点：
  - `MessageRouter` 解锁分支 `MarkAccepted(requestId, request.DeviceId!.Trim())`；
  - `UsbKeyWatcher` 的 `MarkAccepted(requestId, null)`。
- Android `ProtocolClient.unlockStatus(requestId, deviceId)` 在 payload 中增加
  `deviceId`；`BackgroundUnlock.kt`、`MainActivity.kt`（拆分后位于相应文件）传入当前
  `pairing.deviceId` / 回执对应设备。
- `tools/simulate_phone.py` 的 `unlock_status` payload 增加 `deviceId`。
- 文档：`docs/protocol-v2-status.md`、`docs/protocol.md`、`docs/security.md` 同步
  字段与兼容说明（新手机对旧服务仍兼容；旧手机对新服务会收到错误，需升级）。

### 2. nonce 缓存持久化

- `UnlockVerifier` 构造函数增加可选参数 `string? nonceFilePath = null`；`Program.cs`
  传入 `Path.Combine(dataDir, "nonces.json")`。现有测试/调用不传时保持纯内存行为。
- 文件格式：JSON 对象 `{ "<nonce>": <unixSeconds> }`。启动时读取并裁剪早于
  `NonceTtlSeconds`（300 秒）的条目；文件缺失或损坏时记录日志并以空缓存启动。
- 每次成功 `TryAdd` 后原子写入：写 `<path>.tmp` 再 `File.Move(tmp, path, true)`；
  写入失败只记 `ServiceLog`，不阻断解锁。最多保留 4096 条，超出时删除最旧条目。
- 并发：用锁保护字典与落盘，保持 `Verify` 的原子性（先查重放再加入）。
- 文件位于 `C:\ProgramData\BandKey`，沿用现有 SYSTEM/管理员 ACL；不新增权限。

### 3. `build-release.ps1` 防 `--dev`

- 新增函数 `Assert-NoDevReleaseArguments`，在版本校验后、任何构建前执行：
  - 扫描 `installer/` 下所有文本文件（`.iss`、`.ps1`、`.cmd`、`.txt`），若包含
    `--dev`（不区分大小写）则抛出错误中止发布；
  - 扫描 `windows/BandKeyTray/*.cs` 与 `windows/BandKeyService/Program.cs` 之外的服务
    启动相关文件（`windows/BandKeyTray/ServiceApi.cs`、`windows/BandKeyTray/Program.cs`）
    中是否出现以字符串形式传入服务的 `"--dev"`；`Program.cs` 自身的参数解析不检查。
- 该检查纯静态、无副作用，不影响 `-SkipWindows` / `-SkipAndroid` 流程。

### 4. xUnit 测试项目

- 新增 `windows/BandKeyService.Tests/BandKeyService.Tests.csproj`（`net10.0`，
  `IsPackable=false`），引用 `BandKeyService.csproj`，使用 `xunit`、
  `xunit.runner.visualstudio`、`Microsoft.NET.Test.Sdk`。
- 测试类：
  - `UnlockVerifierTests`：合法签名通过、未知设备/错误签名/时间偏差超窗/重复 nonce
    拒绝；重启后（新实例加载同一文件）同一 nonce 被拒；过期 nonce 被裁剪；损坏文件
    容错；撤销签名校验。
  - `UnlockOutcomeStoreTests`：状态单向推进；`MarkAccepted` 绑定 `DeviceId`；
    匹配设备可查询、不匹配/缺失设备返回 null；U 盘记录（无设备）不可被手机查询；
    `FailOutstanding` 收敛；日志文件补收（可写临时目录）。
  - `AutoUnlockStateTests`：未就绪时返回 0；就绪时返回递增 `requestId` 并进入待处理；
    凭据被拒后状态变化。
  - `UsbVolumeIdentityTests`：`NormalizeDiskSerial`、`IsUsableDiskSerial` 边界（占位
    序列号、过短、全相同字符、含 NUL、超长截断）。
- CI `.github/workflows/ci.yml` 的 windows job 在构建服务后增加
  `dotnet test windows/BandKeyService.Tests/BandKeyService.Tests.csproj -c Release --nologo`。

### 5. Android `MainActivity.kt` 拆分

纯移动，不改包名、不改行为与界面；跨文件可见的顶层声明由 `private` 改为
`internal`（或去掉 `private`），每个文件补齐所需 import。

| 新文件 | 内容 |
| --- | --- |
| `MainActivity.kt` | `MainActivity` 类、权限、NFC reader、屏幕广播、onCreate（约 320 行） |
| `UiModels.kt` | `RecoveryStep`、`UiError`、`NfcAvailability`、`NfcPhase`、`NfcScanPurpose`、`UnlockReceipt`、`PcStatus`、`NfcOverwriteTarget` |
| `BandKeyScreen.kt` | `BandKeyScreen` 及其状态与业务函数（配对、解锁、回执、NFC、解绑等） |
| `UnlockScreens.kt` | `UnlockHome`、`PhoneUnlockHome`、`NfcUnlockHome` |
| `DevicesScreen.kt` | `DevicesScreen`、`NfcKeyRow` |
| `SettingsScreen.kt` | `SettingsScreen`、`BrandHeader` |
| `Overlays.kt` | `PairingOverlay`、`ErrorOverlay`、`SuccessOverlay`、`SubmittedOverlay`、`ConfirmUnpairOverlay`、`NfcKeyNameOverlay`、`NfcOverwriteOverlay`、`NfcKeyDeleteOverlay` |
| `Messages.kt` | `pairingError`、`unlockError`、`humanMessage`、`pcStatusSummary`、`targetLabel`、`forName`、`shortDeviceId`、`format*`、`hostFromUrl` |

验证：`powershell -ExecutionPolicy Bypass -File android\build.ps1 compileDebugKotlin`
与 `lintDebug` 通过；不新增依赖、不修改 Gradle 配置。

## 验证计划

- `dotnet test windows/BandKeyService.Tests/BandKeyService.Tests.csproj -c Release`
- `dotnet build windows/BandKeyService/BandKeyService.csproj -c Release`
- `dotnet build windows/BandKeyTray/BandKeyTray.csproj -c Release`
- `python tools/security_regression_test.py`（需先构建 Release 服务；确认现有断言
  已同步 `deviceId`）
- `powershell -ExecutionPolicy Bypass -File tools\pipe_management_test.ps1`
- Android：`compileDebugKotlin`、`lintDebug`
- `build-release.ps1` 语法解析检查 + 新增防 `--dev` 函数的正反例自测（用临时文本，
  不执行完整打包）

## 风险与回退

- 旧版 Android（1.11.0）对新服务查询 `unlock_status` 会收到 `bad_request`；旧客户端
  没有该错误的升级映射，主界面、小组件和 NFC 会把回执显示为“解锁失败”（即使电脑
  已实际受理）。这是收紧查询口的预期代价，不保留无 `deviceId` 的兼容查询；文档写明
  兼容性变化并提示升级手机端。新手机对旧服务仍兼容（旧服务忽略多余字段）。
- nonce 持久化新增一次小文件写入，失败不阻断解锁；文件损坏时自动降级为空缓存。
- Android 拆分不涉及逻辑变更，若编译或 lint 失败可直接从 Git 回退该提交。
