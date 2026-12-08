# U 盘解锁实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 在手机与 NFC 之外增加并列的 U 盘令牌解锁：服务监听可移动卷，托盘写入/管理钥匙令牌，复用现有 `AutoUnlockState` 与凭据提供程序完成登录。

**Architecture:** `BandKeyService` 新增 2 秒轮询的 `UsbKeyWatcher`，读取固定路径 `<DriveRoot>\BandKey\usb-key.json`，用 SHA-256 令牌与卷 GUID/序列号/磁盘序列号匹配后调用 `AutoUnlockState.RequestAutoUnlock()`。托盘生成令牌并管理绑定记录；凭据提供程序新增 usage scenario 上报与门禁，非 `LOGON`/`UNLOCK_WORKSTATION` 场景拒绝自动提交保存的 Windows 密码。Android 与手机 wire protocol 不变。

**Tech Stack:** .NET 10（C# 服务与 WinForms 托盘）、C++17 凭据提供程序、PowerShell 5.1 集成测试、C# 控制台 probe。

**Spec:** `docs/superpowers/specs/2026-12-08-usb-key-unlock-design.md`

## Global Constraints

- 仅支持 `DriveType.Removable && IsReady` 的卷；不支持固定盘、网络卷、无盘符卷。
- 令牌路径固定为 `<DriveRoot>\BandKey\usb-key.json`，文件上限 4096 字节，只读固定路径，不跟随重解析点，不执行内容。
- 令牌 JSON：`v=1`，`type="bandkey-usb-key"`，`keyId` 匹配 `^[0-9a-f]{32}$`，`secret` 为 32 字节随机数的 base64url 编码。
- 存储 `C:\ProgramData\BandKey\usb-keys.json`；一个卷一条记录，最多 16 条；写入方式与 `DeviceStore` 一致（临时文件 + `File.Replace` + `.bak`）。
- 轮询周期 2 秒；单次探测超时 2 秒；瞬时失败重试窗口 10 秒；一次插入只触发一次；同一轮最多触发一个请求。
- 匹配要求 `keyId` + `secretSha256` + `volumeGuid` + `volumeSerial` 全部一致；`diskSerialBound=true` 时还要求 `diskSerial` 一致。
- 磁盘序列号不可用（长度不足 4、无字母数字、全同字符、纯零/空白、常见占位值）时 `diskSerialBound=false`，只绑定卷标识。
- 自动解锁只允许 `CPUS_LOGON=1`、`CPUS_UNLOCK_WORKSTATION=2`；旧版 CP 未上报场景时按允许处理；其他值拒绝。
- 不修改 `Messages.cs`、Android 代码、`credential.bundle` 格式、配对协议、LAN/BLE/WebSocket 入口。
- 日志不得包含 secret、哈希或完整磁盘序列号。
- 代码四空格缩进；PowerShell 测试保持 ASCII；提交使用 Conventional Commit + 中文摘要，并附 `Co-Authored-By: Claude Code <noreply@anthropic.com>`。
- 所有命令从 `bandkey/` 执行，使用 `$dotnet = "$env:USERPROFILE\.dotnet10\dotnet.exe"`。

## Review Focus

- **CredUI/PLAP 凭据泄漏**：服务已连接 CP 且场景不是 LOGON/UNLOCK 时，手机解锁和 U 盘插入都不得产生 `AUTO_UNLOCK`；测试任务 7。
- **挂起或慢速 U 盘 IO**：单个挂起探测不得阻塞轮询或其他卷；超时后按 10 秒窗口消费；测试任务 5。
- **令牌复制到另一支盘**：卷 GUID、卷序列号、磁盘序列号任一不匹配必须忽略；测试任务 4。
- **开机/服务重启时钥匙已在位**：不得触发，必须在锁屏界面重新插拔；测试任务 5。
- **超大或畸形令牌文件**：超过 4096 字节、错误 JSON、错误字段必须安静忽略且不抛出；测试任务 1。

## File Structure

| 文件 | 责任 |
| --- | --- |
| `windows/BandKeyService/UsbKeyToken.cs` | 令牌文件读取、严格解析、SHA-256 与固定时间比较 |
| `windows/BandKeyService/UsbKeyStore.cs` | 钥匙记录模型、原子持久化、增删查、`Touch`、16 条上限 |
| `windows/BandKeyService/UsbVolumeIdentity.cs` | `UsbVolume`/`UsbVolumeDetails`、`IUsbVolumeSource`、真实卷枚举与磁盘序列号 P/Invoke、序列号可用性判定 |
| `windows/BandKeyService/UsbKeyEnrollment.cs` | 盘根校验、令牌读取、记录生成、插入探测匹配 |
| `windows/BandKeyService/UsbKeyWatcher.cs` | 2 秒轮询、插入状态机、瞬时失败重试、异步探测 |
| `windows/BandKeyService/TestUsbVolumeSource.cs` | `--dev --usb-test-root` 使用的合成可移动卷 |
| `windows/BandKeyService/CommandLine.cs` | 新增 `--usb-test-root` |
| `windows/BandKeyService/Program.cs` | 加载存储、构造 watcher、调整 `baseReady`、停止顺序 |
| `windows/BandKeyService/PipeServer.cs` | U 盘命令、`CP_SCENARIO`、`IsUnlockScenarioActive`、状态字段 |
| `windows/BandKeyService/MessageRouter.cs` | 手机解锁/就绪判断改用场景门禁 |
| `windows/BandKeyService/UnlockActivityState.cs` | `RecordUsb` |
| `windows/BandKeyCredentialProvider/src/PipeClient.cpp` | 连接后上报 `CP_SCENARIO:<cpus>` |
| `windows/BandKeyCredentialProvider/src/BandKeyCredentialProvider.cpp/.h` | 场景门禁与文案 |
| `windows/BandKeyTray/UsbKeyWriter.cs` | 枚举可移动盘、生成令牌、写盘 |
| `windows/BandKeyTray/UsbKeysDialog.cs` | 钥匙列表、绑定、删除 |
| `windows/BandKeyTray/ServiceApi.cs` | `UsbKeyInfo`、`UsbKeyCount`、API 包装 |
| `windows/BandKeyTray/TrayPipeClient.cs` | 四个新命令的管道客户端 |
| `windows/BandKeyTray/TechInstrument.cs` | `TechUsbKeyList`、`TechActionGlyph.Drive` |
| `windows/BandKeyTray/TrayPopoverForm.cs` | U 盘动作卡、指标、就绪文案 |
| `windows/BandKeyTray/Program.cs` | 托盘菜单和控制中心接线 |
| `tools/UsbKeyProbe/` | 纯逻辑与状态机 probe |
| `tools/usb_key_test.ps1` | 管理命令、完整解锁链路、场景门禁集成测试 |
| `tools/simulate_phone.py` | 新增 `--expect-unlock-error` 测试断言 |
| `docs/usb-key.md` 等 | 使用、架构、安全、索引与版本 |

---

### Task 1: 令牌解析与 Probe 骨架

**Files:**
- Create: `tools/UsbKeyProbe/UsbKeyProbe.csproj`
- Create: `tools/UsbKeyProbe/Program.cs`
- Create: `windows/BandKeyService/UsbKeyToken.cs`

**Interfaces:**
- Produces: `UsbKeyToken(string KeyId, byte[] Secret)`
- Produces: `UsbKeyToken.TryRead(string path, out UsbKeyToken? token, out string error)`
- Produces: `UsbKeyToken.SecretHash`, `UsbKeyToken.ComputeHash(byte[] secret)`, `UsbKeyToken.HashEquals(string expectedHex, string actualHex)`
- 错误码固定为：`token_missing`、`token_too_large`、`reparse_point`、`token_invalid`

- [ ] **Step 1: 写失败测试**

`tools/UsbKeyProbe/UsbKeyProbe.csproj` 使用 `net10.0`、`Nullable`、`ImplicitUsings`，并 `ProjectReference` 指向 `..\..\windows\BandKeyService\BandKeyService.csproj`。

`Program.cs` 建一个 `Run(string name, Action test)`，失败时打印名称并返回非零，成功打印 `UsbKeyProbe: PASS`。先写以下用例：

```csharp
Run("token-valid", () => {
    var path = WriteToken(ValidJson());
    Assert(UsbKeyToken.TryRead(path, out var token, out var error), error);
    Assert(token!.KeyId == s_keyId, "keyId");
    Assert(token.SecretHash == s_expectedHash, "hash");
});
Run("token-too-large", () => {
    var path = WriteRaw(new byte[4097]);
    Assert(!UsbKeyToken.TryRead(path, out _, out var error) && error == "token_too_large", error);
});
Run("token-bad-version", ... /* v:2 => token_invalid */);
Run("token-bad-keyid", ... /* 大写或 31 位 => token_invalid */);
Run("token-bad-secret", ... /* 31 字节 => token_invalid */);
Run("token-malformed", ... /* "{" => token_invalid */);
Run("token-missing", ... /* 不存在路径 => token_missing */);
Run("hash-fixed-time", () => {
    Assert(UsbKeyToken.HashEquals(s_expectedHash, s_expectedHash), "equal");
    Assert(!UsbKeyToken.HashEquals(s_expectedHash, new string('0', 64)), "different");
});
```

测试辅助 `ValidJson` 使用固定 `keyId`、固定 32 字节 secret（例如全 `0x01`）、`v=1`、`type="bandkey-usb-key"`；secret 字段用 base64url 无填充编码。

- [ ] **Step 2: 运行确认失败**

Run: `& $dotnet run --project tools\UsbKeyProbe -c Release`
Expected: 编译失败，提示 `UsbKeyToken` 不存在。

- [ ] **Step 3: 实现令牌解析**

`TryRead` 依次检查：文件存在、父目录与文件均非 `FileAttributes.ReparsePoint`、`FileInfo.Length <= 4096`、UTF-8 JSON 对象、`v == 1`、`type == "bandkey-usb-key"`、`keyId` 正则 `^[0-9a-f]{32}$`、`secret` 按 base64url（`-`→`+`、`_`→`/`、补 `=`）解码后恰为 32 字节。`SecretHash` 为 `SHA256(secret)` 的小写十六进制；`HashEquals` 用 `CryptographicOperations.FixedTimeEquals` 比较两段 ASCII 字节。

- [ ] **Step 4: 运行确认通过**

Run: `& $dotnet run --project tools\UsbKeyProbe -c Release`
Expected: `UsbKeyProbe: PASS`。

- [ ] **Step 5: 提交**

```powershell
git add windows\BandKeyService\UsbKeyToken.cs tools\UsbKeyProbe
git commit -m "feat: 增加 U 盘令牌解析" -m "Co-Authored-By: Claude Code <noreply@anthropic.com>"
```

---

### Task 2: 钥匙存储

**Files:**
- Create: `windows/BandKeyService/UsbKeyStore.cs`
- Modify: `tools/UsbKeyProbe/Program.cs`

**Interfaces:**
- Consumes: Task 1 无
- Produces: `UsbKeyRecord(...)`，字段顺序固定为 `KeyId, Name, VolumeLabel, SecretSha256, VolumeGuid, VolumeSerial, DiskSerial, DiskSerialBound, CreatedAt, LastUsedAt`
- Produces: `UsbKeyStore(string path)`、`Count`、`Keys`、`Load()`、`FindByKeyId`、`FindByVolume`、`AddOrReplace(UsbKeyRecord record, out bool replaced)`、`Remove(string keyId)`、`Touch(string keyId, DateTimeOffset at)`
- `VolumeSerial` 以 8 位大写十六进制字符串保存
- 存储 JSON 使用 camelCase；根对象为 `{ "version": 1, "keys": [...] }`

- [ ] **Step 1: 写失败测试**

在 probe 中加入（每个用例使用独立临时目录）：

```csharp
Run("store-add-reload", ...);       // AddOrReplace 后新建 store.Load()，记录仍在
Run("store-replace-volume", ...);   // 同 VolumeGuid 新 keyId => Count 1、replaced=true
Run("store-remove", ...);           // Remove 返回 true，再删返回 false
Run("store-limit", ...);            // 16 条后第 17 个不同卷抛 InvalidOperationException("limit_reached")
Run("store-backup", ...);           // 两次写入生成 .bak，损坏主文件后 Load 从 .bak 恢复
Run("store-touch", ...);            // Touch 更新 LastUsedAt 并持久化
```

- [ ] **Step 2: 运行确认失败**

Run: `& $dotnet run --project tools\UsbKeyProbe -c Release`
Expected: 编译失败，`UsbKeyStore` 不存在。

- [ ] **Step 3: 实现存储**

复制 `DeviceStore` 的原子写入方式：`path + ".tmp"`、`FileOptions.WriteThrough`、`Flush(true)`、`File.Replace(temp, path, path + ".bak")`。`Load` 先读主文件，失败读 `.bak` 并尝试修复主文件，两者都失败时使用空列表并写 `[store]` 日志。`AddOrReplace` 按 `VolumeGuid`（`OrdinalIgnoreCase`）替换；新增且 `Count >= 16` 时抛出 `InvalidOperationException("limit_reached")`。所有公共成员在 `_gate` 内操作。

- [ ] **Step 4: 运行确认通过**

Run: `& $dotnet run --project tools\UsbKeyProbe -c Release`
Expected: `UsbKeyProbe: PASS`。

- [ ] **Step 5: 提交**

```powershell
git add windows\BandKeyService\UsbKeyStore.cs tools\UsbKeyProbe\Program.cs
git commit -m "feat: 增加 U 盘钥匙存储" -m "Co-Authored-By: Claude Code <noreply@anthropic.com>"
```

---

### Task 3: 卷标识与测试卷源

**Files:**
- Create: `windows/BandKeyService/UsbVolumeIdentity.cs`
- Create: `windows/BandKeyService/TestUsbVolumeSource.cs`
- Modify: `tools/UsbKeyProbe/Program.cs`

**Interfaces:**
- Produces: `UsbVolume(string RootPath, string VolumeGuid)`
- Produces: `UsbVolumeDetails(UsbVolume Volume, uint VolumeSerial, string VolumeLabel, string? DiskSerial)`
- Produces: `IUsbVolumeSource`：`IReadOnlyList<UsbVolume> Enumerate()`、`UsbVolume? FindByRoot(string driveRoot)`、`UsbVolumeDetails Describe(UsbVolume volume)`
- Produces: `WindowsUsbVolumeSource : IUsbVolumeSource`
- Produces: `TestUsbVolumeSource(string rootPath) : IUsbVolumeSource`
- Produces: `UsbVolumeIdentity.NormalizeDiskSerial(string? raw)`、`UsbVolumeIdentity.IsUsableDiskSerial(string? raw)`

- [ ] **Step 1: 写失败测试**

```csharp
Run("disk-serial-usable", ...);     // "ABC12345" true；"00000000"/"AAAAAAAA"/"   "/"N/A"/"usb"/"abc" false
Run("disk-serial-normalize", ...);  // "  ABC123\0 " => "ABC123"
Run("test-source-describe", ...);   // Enumerate/FindByRoot/Describe 返回同一合成 GUID、0x12345678、BANDKEY-TEST、TESTDISK0001
Run("windows-source-smoke", () => {
    var source = new WindowsUsbVolumeSource();
    _ = source.Enumerate(); // 不抛异常即可
});
```

- [ ] **Step 2: 运行确认失败**

Run: `& $dotnet run --project tools\UsbKeyProbe -c Release`
Expected: 编译失败，类型不存在。

- [ ] **Step 3: 实现卷标识**

`WindowsUsbVolumeSource.Enumerate` 遍历 `DriveInfo.GetDrives()`，只保留 `DriveType.Removable && IsReady`；`RootPath` 为根目录全名（以 `\` 结尾），`VolumeGuid` 来自 `GetVolumeNameForVolumeMountPointW`；单个卷失败时跳过，不影响其他卷。`FindByRoot` 用 `Path.GetFullPath` 规范化并确认根目录属于可移动卷。`Describe` 用 `GetVolumeInformationW` 取卷序列号和卷标；用卷句柄 + `IOCTL_STORAGE_GET_DEVICE_NUMBER` 取物理盘号，再打开 `\\.\PhysicalDriveN` 用 `IOCTL_STORAGE_QUERY_PROPERTY`（`StorageDeviceProperty`）读取 `SerialNumberOffset`，从该偏移读取到 NUL 或最多 64 字节。任何 P/Invoke 失败返回 `null` 磁盘序列号，不抛出。

`NormalizeDiskSerial` 去除首尾空白和 NUL，截断到 64 字符。`IsUsableDiskSerial` 在规范化后要求：长度 4–64、至少一个字母或数字、不能全为同一字符、不能全为零/空白、且不在占位值集合 `N/A, NA, NONE, UNKNOWN, DEFAULT, USB, DISK, STORAGE`（忽略大小写）。

`TestUsbVolumeSource` 把构造参数规范化为带尾 `\` 的根路径，`VolumeGuid` 固定为 `\\?\Volume{00000000-0000-0000-0000-000000000001}\`，`VolumeSerial=0x12345678`，`VolumeLabel="BANDKEY-TEST"`，`DiskSerial="TESTDISK0001"`；`FindByRoot` 只匹配这个根路径。

- [ ] **Step 4: 运行确认通过**

Run: `& $dotnet run --project tools\UsbKeyProbe -c Release`
Expected: `UsbKeyProbe: PASS`。

- [ ] **Step 5: 提交**

```powershell
git add windows\BandKeyService\UsbVolumeIdentity.cs windows\BandKeyService\TestUsbVolumeSource.cs tools\UsbKeyProbe\Program.cs
git commit -m "feat: 增加 U 盘卷标识" -m "Co-Authored-By: Claude Code <noreply@anthropic.com>"
```

---

### Task 4: 绑定与插入探测

**Files:**
- Create: `windows/BandKeyService/UsbKeyEnrollment.cs`
- Modify: `tools/UsbKeyProbe/Program.cs`

**Interfaces:**
- Consumes: Task 1、2、3 的 `UsbKeyToken`、`UsbKeyStore`、`UsbVolume`、`IUsbVolumeSource`
- Produces: `UsbProbeStatus { Matched, Ignored, Transient }`
- Produces: `UsbKeyProbeResult(UsbProbeStatus Status, UsbKeyRecord? Key, string Reason)` + 静态 `Matched`/`Ignored`/`Transient`
- Produces: `IUsbKeyProbe.Probe(UsbVolume volume)`
- Produces: `UsbKeyCheckResult(bool Ok, bool Bound, string? KeyId, string? Name, bool HasTokenFile, string? DriveLetter, string? VolumeLabel, string? Error)`
- Produces: `UsbKeyRegisterResult(UsbKeyRecord? Key, string? Error)`
- Produces: `UsbKeyEnrollment(IUsbVolumeSource volumes, UsbKeyStore store)`、`Check(string driveRoot)`、`Register(string driveRoot, string name)`、`Probe(UsbVolume volume)`

- [ ] **Step 1: 写失败测试**

测试里用 `FakeVolumeSource`（根路径、GUID、序列号、卷标、磁盘序列号可配置，可配置 `Describe` 抛 `IOException`）和临时 `UsbKeyStore`：

```csharp
Run("enroll-register", ...);            // 记录 volumeGuid/VolumeSerial("12345678")/DiskSerialBound=true
Run("enroll-check", ...);               // 未绑定：Ok=true、Bound=false、HasTokenFile=true
Run("probe-match", ...);                // Matched
Run("probe-secret-mismatch", ...);      // Ignored("secret_mismatch")
Run("probe-volume-mismatch", ...);      // Ignored("volume_mismatch")
Run("probe-disk-mismatch", ...);        // Ignored("disk_mismatch")
Run("probe-unbound-disk", ...);         // 合成 "00000000" => DiskSerialBound=false；换磁盘序列号仍 Matched
Run("probe-transient", ...);            // Describe 抛 IOException => Transient("read_error")
```

- [ ] **Step 2: 运行确认失败**

Run: `& $dotnet run --project tools\UsbKeyProbe -c Release`
Expected: 编译失败，`UsbKeyEnrollment` 不存在。

- [ ] **Step 3: 实现绑定与探测**

`Check`：`FindByRoot` 为空返回 `Ok=false, Error="not_removable"`；否则 `HasTokenFile = File.Exists(TokenPath)`，按 `VolumeGuid` 查记录，返回盘符（根路径去尾 `\`）和卷标。

`Register`：校验卷、读令牌（失败返回 `token_missing`/`token_invalid`）、`Describe`、生成记录（名称 trim 后最长 64，空时用卷标，再空则 `"U 盘钥匙"`）、`AddOrReplace`。`VolumeSerial` 用 `details.VolumeSerial.ToString("X8")`；磁盘序列号可用时保存规范化值并置 `DiskSerialBound=true`，否则 `DiskSerial=null`、`DiskSerialBound=false`。`limit_reached` 和 IO 异常转为错误字符串。

`Probe`：`Describe(volume)` 后调用 `UsbKeyToken.TryRead`；按 token `keyId` 查记录；依次比较 `SecretHash`（`HashEquals`）、`volumeGuid`、`volumeSerial`、必要时 `diskSerial`。令牌缺失/格式错误/未知 keyId/任何不匹配返回 `Ignored(reason)`；`IOException`、`UnauthorizedAccessException`、`Win32Exception` 返回 `Transient("read_error")`。

- [ ] **Step 4: 运行确认通过**

Run: `& $dotnet run --project tools\UsbKeyProbe -c Release`
Expected: `UsbKeyProbe: PASS`。

- [ ] **Step 5: 提交**

```powershell
git add windows\BandKeyService\UsbKeyEnrollment.cs tools\UsbKeyProbe\Program.cs
git commit -m "feat: 增加 U 盘绑定与探测" -m "Co-Authored-By: Claude Code <noreply@anthropic.com>"
```

---

### Task 5: 插入状态机

**Files:**
- Create: `windows/BandKeyService/UsbKeyWatcher.cs`
- Modify: `windows/BandKeyService/UnlockActivityState.cs`
- Modify: `tools/UsbKeyProbe/Program.cs`

**Interfaces:**
- Consumes: Task 1–4
- Produces: `IUnlockScenarioGate { bool IsUnlockScenarioActive { get; } }`
- Produces: `UnlockActivityState.RecordUsb(string name)`（只把最近方式记为 `usb`，不改 NFC 字段）
- Produces: `UsbKeyWatcherOptions(TimeSpan PollInterval, TimeSpan ProbeTimeout, TimeSpan RetryWindow)`，`Default` 为 2 秒 / 2 秒 / 10 秒
- Produces: `UsbKeyWatcher(IUsbVolumeSource volumes, IUsbKeyProbe probe, UsbKeyStore keys, AutoUnlockState autoUnlock, IUnlockScenarioGate gate, Func<bool> credentialsUsable, UnlockActivityState activity, UnlockOutcomeStore outcomes, UsbKeyWatcherOptions? options = null, TimeProvider? time = null)`
- Produces: `Start()`、`Seed()`、`Task TickAsync(CancellationToken ct = default)`、`Task ReplugAsync()`、`bool SupportsReplugTest`、`ValueTask DisposeAsync()`

- [ ] **Step 1: 写失败测试**

用 `ManualTimeProvider : TimeProvider`（可 `Advance`）、`FakeGate`（可切换）、`FakeProbe`（按顺序返回结果，可阻塞）和临时目录。`AutoUnlockState(() => true)`，收到请求后测试用 `TryAcknowledge` 关闭窗口。

```csharp
Run("watcher-triggers-once", ...);        // 插入 -> 2 次 Tick -> 1 次请求；继续 Tick 仍为 1
Run("watcher-seed-no-trigger", ...);      // Seed 时已在位 -> Tick 不触发
Run("watcher-not-locked", ...);           // gate=false 插入 -> 消费；gate=true 后仍不触发
Run("watcher-replug", ...);               // 拔出再插 -> 第 2 次请求
Run("watcher-pending", ...);              // 已有待处理 -> 消费，不叠加
Run("watcher-multiple", ...);             // 两个新卷都 Matched -> 只触发 1 次
Run("watcher-multiple-delayed", ...);     // A 立即触发、B 慢探测后 Matched -> 仍只 1 次
Run("watcher-later-round-triggers", ...); // A 触发并确认后，新一轮插入 B -> 第 2 次请求
Run("watcher-transient-retry", ...);      // Transient 后下一 Tick Matched -> 触发
Run("watcher-transient-timeout", ...);    // 持续 Transient，时间推进 12 秒 -> 消费，不触发
Run("watcher-slow-probe", ...);           // A 阻塞、B 立即 Matched，ProbeTimeout=20ms -> B 触发且 Tick 不阻塞
```

- [ ] **Step 2: 运行确认失败**

Run: `& $dotnet run --project tools\UsbKeyProbe -c Release`
Expected: 编译失败，`UsbKeyWatcher` 不存在。

- [ ] **Step 3: 实现 watcher**

维护 `_present`、`_consumed`、`_firstSeen`、`_discoveredRound`、`_round`、`_probes`（GUID → `Task<UsbKeyProbeResult>`）、`_probeStarted`；全部在 `_gate` 内。每轮 Tick 给本轮新出现的卷分配同一 `_discoveredRound`；某卷触发成功后，同轮其余未消费卷一并加入 `_consumed`，慢探测在后续 Tick 返回也不再触发；不同轮次的新插入仍可触发。`Seed()` 枚举当前卷并同时放入 `_present`/`_consumed`；`Start()` 先 `Seed()` 再用 `PeriodicTimer(options.PollInterval, time)` 跑循环。`TickAsync` 用 `SemaphoreSlim(1,1)` 串行化：

1. 枚举卷；移除已消失卷的三个状态。
2. 新卷记入 `_present` 和 `_firstSeen`。
3. 对未消费的新卷依次判断：`!gate.IsUnlockScenarioActive` → 消费 `not_locked`；`!credentialsUsable()` 或 `autoUnlock.CredentialRejected` → 消费 `credential_unavailable`；`autoUnlock.HasPendingAutoUnlock` → 消费 `already_pending`；否则启动探测任务（每卷最多一个）。
4. 处理已完成探测：`Matched` 且本轮尚未触发 → `RequestAutoUnlock()`；返回值 >0 时 `MarkAccepted`、`RecordUsb(key.Name)`、`Touch(key.KeyId, now)`、写 `[usb] triggered` 日志，并把同 `_discoveredRound` 的其他未消费卷一并消费；返回 0 只写日志。随后消费该卷。其余 `Matched` 只消费；`Ignored` 消费并写 `[usb] ignored ... reason=`；`Transient` 在窗口内保留等待下一轮，超窗消费并记 `read_timeout`。
5. 超过 `ProbeTimeout` 的未完成探测从 `_probes` 移除并视为瞬时失败；被放弃的后台任务不等待。

`ReplugAsync` 清空 `_present`/`_consumed`/`_firstSeen`/`_discoveredRound`/`_probes`/`_probeStarted` 后调用一次 `TickAsync`；`SupportsReplugTest` 仅在 `volumes is TestUsbVolumeSource` 时为 true。`DisposeAsync` 取消循环并最多等 3 秒。

- [ ] **Step 4: 运行确认通过**

Run: `& $dotnet run --project tools\UsbKeyProbe -c Release`
Expected: `UsbKeyProbe: PASS`。

- [ ] **Step 5: 提交**

```powershell
git add windows\BandKeyService\UsbKeyWatcher.cs windows\BandKeyService\UnlockActivityState.cs tools\UsbKeyProbe\Program.cs
git commit -m "feat: 增加 U 盘插入状态机" -m "Co-Authored-By: Claude Code <noreply@anthropic.com>"
```

---

### Task 6: 服务命令与接线

**Files:**
- Modify: `windows/BandKeyService/CommandLine.cs`
- Modify: `windows/BandKeyService/Program.cs`
- Modify: `windows/BandKeyService/PipeServer.cs`
- Modify: `windows/BandKeyService/MessageRouter.cs`
- Create: `tools/usb_key_test.ps1`

**Interfaces:**
- Consumes: Task 1–5
- Produces: `CommandLineOptions.UsbTestRoot`
- Produces: `PipeServer(..., UsbKeyStore usbKeys, UsbKeyEnrollment enrollment, IUsbVolumeSource volumes, bool devMode = false, string? pipeSuffix = null)`
- Produces: `PipeServer : IUnlockScenarioGate`，`IsUnlockScenarioActive`
- Produces: `PipeServer.SetUsbWatcher(UsbKeyWatcher watcher)`
- 托盘命令：`LIST_USB_KEYS`（`USB_KEYS`）、`CHECK_USB_KEY`（`USB_KEY_CHECK`）、`REGISTER_USB_KEY`（`USB_KEY_REGISTERED`）、`DELETE_USB_KEY`（`USB_KEY_DELETED`）、`USB_TEST_REPLUG`（`USB_TEST_REPLUG_RESULT`）
- `BuildStatusResponse()` 增加 `usbKeyCount`

- [ ] **Step 1: 写失败的集成测试**

`tools/usb_key_test.ps1` 保持 ASCII，复用 `pipe_management_test.ps1` 的 `Get-FreeTcpPort`、`Invoke-TrayPipe`、`Start-Job` 模式。启动参数：

```powershell
& $dotnet $dll --urls "http://127.0.0.1:$port" --config $cfg --dev `
    --usb-test-root $usbRoot --pipe-suffix $suffix `
    --lan-tcp-port $lanTcpPort --lan-udp-port $lanUdpPort
```

断言顺序：

1. `LIST_USB_KEYS` 为空且 `GET_STATUS.usbKeyCount=0`。
2. 写入 `$usbRoot\BandKey\usb-key.json`（32 字节随机 secret、base64url、32 位十六进制 keyId）。
3. `CHECK_USB_KEY {driveRoot=$usbRoot}` → `ok=true`、`bound=false`、`hasTokenFile=true`、`volumeLabel=BANDKEY-TEST`。
4. `REGISTER_USB_KEY {driveRoot=$usbRoot,name="测试 U 盘"}` → 成功，返回记录 `volumeSerial=12345678`、`diskSerialBound=true`。
5. `LIST_USB_KEYS` → 1 条，`present=true`，`driveLetter` 等于 `$usbRoot` 去尾 `\`；`GET_STATUS.usbKeyCount=1`。
6. 再次注册同一卷 → 成功且仍为 1 条（替换）。
7. `DELETE_USB_KEY` → 成功，列表为空；再次删除返回 `not_found`。
8. 重新注册后重启服务，`LIST_USB_KEYS` 仍为 1 条。
9. 用 `$runDir`（不是测试卷根）调用 `CHECK_USB_KEY`/`REGISTER_USB_KEY` → `ok=false` / `error=not_removable`。
10. 写入 5000 字节令牌后 `REGISTER_USB_KEY` → `error=token_invalid`。

- [ ] **Step 2: 运行确认失败**

先构建服务：`& $dotnet build windows\BandKeyService\BandKeyService.csproj -c Release`
Run: `powershell -ExecutionPolicy Bypass -File tools\usb_key_test.ps1`
Expected: 失败，`unknown_command` 或 `usbKeyCount` 缺失。

- [ ] **Step 3: 实现服务接线**

- `CommandLine`：解析 `--usb-test-root <path>`，仅当 `devMode` 时保留，否则置 null。
- `Program`：构造 `UsbKeyStore(Path.Combine(dataDir, "usb-keys.json"))` 并 `Load()`；卷源用 `TestUsbVolumeSource`（dev + test root）或 `WindowsUsbVolumeSource`；构造 `UsbKeyEnrollment`；`AutoUnlockState` 的 `baseReady` 改为 `(store.Devices.Count > 0 || usbKeys.Count > 0) && (options.DevMode || credentials.IsUsable)`；把新依赖传给 `PipeServer`；构造并 `Start()` watcher，`SetUsbWatcher`；停止顺序为 watcher → pipes → lan。
- `PipeServer`：四条管理命令；`LIST_USB_KEYS` 在响应时枚举当前卷，返回 `keyId,name,volumeLabel,driveLetter,present,diskSerialBound,createdAt,lastUsedAt`；`REGISTER_USB_KEY` 返回 `{event:"USB_KEY_REGISTERED", success, error, key:{...同 LIST 单项}}`；注册/删除后调用 `NotifyBaseStateChanged()`；`USB_TEST_REPLUG` 仅在 `_devMode && watcher.SupportsReplugTest` 时执行并等待 `ReplugAsync()`，否则 `success=false,error=not_available`。注册成功写 `[usb] enrolled key=<id8> volume=<guid> diskSerialBound=<bool>`（替换时写 `[usb] replaced ...`），删除写 `[usb] removed key=<id8>`，不记录 secret、哈希或完整磁盘序列号。
- `MessageRouter`：`status_result.providerConnected` 保持管道状态，`isLocked` 和 `ready` 使用 `IsUnlockScenarioActive`（dev 无 CP 时保持原放宽行为）；`unlock` 在非 dev 下用场景门禁替代单纯的管道连接检查。
- `Program.cs` 开发模式 `/status` 同步 `usbKeyCount` 与 `isLocked = pipes.IsUnlockScenarioActive`。

- [ ] **Step 4: 运行确认通过**

Run: `powershell -ExecutionPolicy Bypass -File tools\usb_key_test.ps1`
Expected: `usb_key_test: PASS`。
Run: `powershell -ExecutionPolicy Bypass -File tools\pipe_management_test.ps1`
Expected: `pipe_management: PASS`。

- [ ] **Step 5: 提交**

```powershell
git add windows\BandKeyService\CommandLine.cs windows\BandKeyService\Program.cs `
    windows\BandKeyService\PipeServer.cs windows\BandKeyService\MessageRouter.cs `
    tools\usb_key_test.ps1
git commit -m "feat: 接入 U 盘解锁服务命令" -m "Co-Authored-By: Claude Code <noreply@anthropic.com>"
```

---

### Task 7: CP 场景门禁与完整链路

**Files:**
- Modify: `windows/BandKeyService/PipeServer.cs`
- Modify: `windows/BandKeyService/MessageRouter.cs`
- Modify: `windows/BandKeyCredentialProvider/src/PipeClient.cpp`
- Modify: `windows/BandKeyCredentialProvider/src/BandKeyCredentialProvider.cpp`
- Modify: `windows/BandKeyCredentialProvider/src/BandKeyCredentialProvider.h`
- Modify: `tools/simulate_phone.py`
- Modify: `tools/usb_key_test.ps1`

**Interfaces:**
- Produces: CP → 服务首行 `CP_SCENARIO:<cpus>`
- Produces: `IsUnlockScenarioActive` 语义：CP 已连接且（未上报场景或场景为 1/2）
- Produces: CP 非登录场景回 `AUTO_UNLOCK_ACK:<id>` + `UNLOCK_RESULT:<id>:not_login_scenario`
- Produces: `simulate_phone.py --expect-unlock-error <code>`

- [ ] **Step 1: 扩展失败测试**

在 `usb_key_test.ps1` 增加假 CP job：连接 `BandKeyPipe$suffix`，先发 `CP_SCENARIO:<n>`，循环读取 `AUTO_UNLOCK:*`，依次回 `AUTO_UNLOCK_ACK`、`AUTO_UNLOCK_SUBMITTED`、`UNLOCK_RESULT:<id>:success`，并把收到的行写入 `$probeOut`。断言：

1. 不发送场景行（旧版 CP）时，注册 + `USB_TEST_REPLUG` 仍产生 `AUTO_UNLOCK`。
2. `CP_SCENARIO:2` 时 `USB_TEST_REPLUG` 产生 `AUTO_UNLOCK`，`GET_STATUS.lastUnlockMethod=usb`，钥匙 `lastUsedAt` 非空。
3. 不重新插拔，等待 3 秒，`AUTO_UNLOCK` 计数不变。
4. 再次 `USB_TEST_REPLUG` → 计数 +1。
5. `CP_SCENARIO:3`（CredUI）后 `USB_TEST_REPLUG` 等待 3 秒不产生新的 `AUTO_UNLOCK`。
6. 场景 3 下配对手机并发送 `unlock`，`simulate_phone.py --expect-unlock-error computer_not_locked` 通过。
7. 切回 `CP_SCENARIO:2` 后 `USB_TEST_REPLUG` 恢复触发。

- [ ] **Step 2: 运行确认失败**

Run: `powershell -ExecutionPolicy Bypass -File tools\usb_key_test.ps1`
Expected: 场景行被忽略，CredUI 断言失败（出现 `AUTO_UNLOCK`）。

- [ ] **Step 3: 实现服务端门禁**

`PipeServer` 增加 `_cpScenario`（连接建立和断开时置 null）。`HandleCpLine` 解析 `CP_SCENARIO:`：能解析且值为 1/2 时允许，其他解析结果（含 3/4/0/非法数字）为拒绝；解析失败也拒绝。设置后重发 `UNLOCK_READY:<state.UnlockReady && IsUnlockScenarioActive>`。

`IsUnlockScenarioActive` 必须无锁读取：`_cpConnected` 与 `_cpScenario` 用 volatile；`_cpScenario` 以 `-1` 表示未上报、`0` 表示拒绝、`1/2` 表示允许，连接建立/断开时置 `-1`，`CP_SCENARIO` 解析失败或非 1/2 置 `0`。属性返回 `_cpConnected && (_cpScenario == -1 || _cpScenario == 1 || _cpScenario == 2)`，不获取 `_gate`，避免与 watcher 的 `_gate` 形成锁序。`OnUnlockReadyChanged`、连接后的首次 `UNLOCK_READY`、`BuildStatusResponse.isLocked` 都使用它。`OnAutoUnlockRequested` 在 CP 已连接但场景非登录时取消窗口、`MarkCompleted(false, "not_login_scenario")`、写日志并返回；CP 未连接时保留原有 `component_not_connected` 路径。

`MessageRouter.unlock` 使用：

```csharp
if (!context.Pipes.IsUnlockScenarioActive
    && (!context.DevMode || context.Pipes.IsCredentialProviderConnected))
{
    return Error("computer_not_locked", "电脑当前未锁定或解锁组件未就绪");
}
```

`status_result.isLocked` 使用 `IsUnlockScenarioActive`；`providerConnected` 不变。`ready` 在 dev 下仅在 CP 已连接且场景拒绝时收紧。

- [ ] **Step 4: 实现 CP 侧门禁**

`PipeClient::Run` 在 `pipe_` 赋值后，若 `owner_.UsageScenario() > 0`，发送 `CP_SCENARIO:<cpus>`。`BandKeyCredential::OnAutoUnlock` 先判断 `provider_.UsageScenario()`：不是 `CPUS_LOGON`/`CPUS_UNLOCK_WORKSTATION` 时发送 ACK 和 `UNLOCK_RESULT:<id>:not_login_scenario`，不设置 `authorized_`/`autoUnlockPending_`，不 `NotifyCredentialsChanged`。`StatusText()` 改为：已授权 `已收到解锁授权，正在解锁…`、就绪 `等待手机或 U 盘解锁`、未就绪 `未检测到可用钥匙`。

`simulate_phone.py` 新增 `--expect-unlock-error`：当 `unlock_result` 是 `error` 时比较 `payload.code`，匹配则正常退出；未收到错误或 code 不符则 `SystemExit`。不改变默认行为。

- [ ] **Step 5: 构建并运行**

Run: `& $dotnet build windows\BandKeyService\BandKeyService.csproj -c Release`
Run: `powershell -ExecutionPolicy Bypass -File windows\BandKeyCredentialProvider\build.ps1`
Run: `powershell -ExecutionPolicy Bypass -File tools\usb_key_test.ps1`
Expected: `usb_key_test: PASS`。
Run: `powershell -ExecutionPolicy Bypass -File tools\pipe_e2e_test.ps1`
Expected: 原有测试仍通过（假 CP 不发场景行，按旧版兼容）。

- [ ] **Step 6: 提交**

```powershell
git add windows\BandKeyService\PipeServer.cs windows\BandKeyService\MessageRouter.cs `
    windows\BandKeyCredentialProvider\src tools\simulate_phone.py tools\usb_key_test.ps1
git commit -m "security: 限制 CP 仅在登录场景自动解锁" -m "Co-Authored-By: Claude Code <noreply@anthropic.com>"
```

---

### Task 8: 托盘 API 与令牌写盘

**Files:**
- Modify: `windows/BandKeyTray/ServiceApi.cs`
- Modify: `windows/BandKeyTray/TrayPipeClient.cs`
- Create: `windows/BandKeyTray/UsbKeyWriter.cs`

**Interfaces:**
- Produces: `UsbKeyInfo(string KeyId, string Name, string VolumeLabel, string? DriveLetter, bool Present, bool DiskSerialBound, DateTimeOffset CreatedAt, DateTimeOffset? LastUsedAt)`
- Produces: `UsbKeyCheckInfo(bool Ok, bool Bound, string? KeyId, string? Name, bool HasTokenFile, string? DriveLetter, string? VolumeLabel, string? Error)`
- Produces: `UsbKeyRegistration(bool Success, string Error, UsbKeyInfo? Key)`
- Produces: `ServiceStatus.UsbKeyCount`
- Produces: `ServiceApi.GetUsbKeysAsync/CheckUsbKeyAsync/RegisterUsbKeyAsync/DeleteUsbKeyAsync`
- Produces: `UsbDriveInfo(string RootPath, string Label, long TotalBytes, long FreeBytes)`
- Produces: `UsbKeyWriter.GetRemovableDrives()`、`UsbKeyWriter.WriteToken(string driveRoot)`（返回 keyId）

- [ ] **Step 1: 实现托盘 API**

`TrayPipeClient` 按现有 `SendRawAsync` 模式解析四条命令：

- `LIST_USB_KEYS` → `keys` 数组反序列化为 `List<UsbKeyInfo>`。
- `CHECK_USB_KEY` → `USB_KEY_CHECK` 对象。
- `REGISTER_USB_KEY` → `success`/`error`/`key`。失败不抛异常，返回 `UsbKeyRegistration(false, error, null)`。
- `DELETE_USB_KEY` → 成功返回，失败抛 `InvalidOperationException(error)`。

`ServiceStatus` 在 `NfcLastUsedAt` 后增加 `int UsbKeyCount`（JSON 缺省为 0）。

- [ ] **Step 2: 实现 UsbKeyWriter**

`GetRemovableDrives`：`DriveInfo.GetDrives()` 中 `DriveType.Removable && IsReady`，返回根路径、卷标（空时 `"可移动磁盘"`）、总容量、可用空间。

`WriteToken`：规范化为带尾 `\` 的根路径；拒绝根路径、`BandKey` 目录和令牌文件上的重解析点；生成 16 字节 keyId（`Guid.NewGuid().ToString("N")`）和 32 字节随机 secret；用 `FileMode.Create`、`FileOptions.WriteThrough` 写入 JSON 并 `Flush(true)`；返回 keyId。secret 用 `Convert.ToBase64String(...).TrimEnd('=').Replace('+','-').Replace('/','_')`。错误用中文 `InvalidOperationException`，例如 `"该 U 盘不可写或已被 BitLocker 锁定"`。

- [ ] **Step 3: 构建**

Run: `& $dotnet build windows\BandKeyTray\BandKeyTray.csproj -c Release`
Expected: 构建成功。

- [ ] **Step 4: 提交**

```powershell
git add windows\BandKeyTray\ServiceApi.cs windows\BandKeyTray\TrayPipeClient.cs windows\BandKeyTray\UsbKeyWriter.cs
git commit -m "feat: 增加托盘 U 盘钥匙接口" -m "Co-Authored-By: Claude Code <noreply@anthropic.com>"
```

---

### Task 9: 托盘钥匙对话框与控制中心

**Files:**
- Modify: `windows/BandKeyTray/TechInstrument.cs`
- Create: `windows/BandKeyTray/UsbKeysDialog.cs`
- Modify: `windows/BandKeyTray/TrayPopoverForm.cs`
- Modify: `windows/BandKeyTray/Program.cs`

**Interfaces:**
- Consumes: Task 8 的 `ServiceApi`、`UsbKeyInfo`、`UsbKeyWriter`
- Produces: `TechUsbKeyList : Control`：`SetKeys(IEnumerable<UsbKeyInfo>)`、`SelectedKey`、`SelectionChanged`
- Produces: `TechActionGlyph.Drive`
- Produces: `UsbKeysDialog(ServiceApi api, IReadOnlyList<UsbKeyInfo> keys)`
- Produces: `Program.ShowUsbKeys()` 与托盘菜单项

- [ ] **Step 1: 添加列表控件与图标**

在 `TechInstrument.cs` 中仿照 `TechDeviceList` 新增 `TechUsbKeyList`：表头“名称 / 卷标·盘符 / 最近使用”，行高 44，空列表显示“尚未绑定 U 盘”和一行操作提示；选中、悬停、滚轮、键盘上下键行为与 `TechDeviceList` 一致。`UsbKeyInfo` 不在位时盘符列显示“未插入”，`DiskSerialBound=false` 时名称旁显示“仅卷标识”。

`TechActionGlyph` 增加 `Drive`，在绘制 switch 中画圆角矩形盘体、槽线和接口。

- [ ] **Step 2: 实现 UsbKeysDialog**

布局复用 `DevicesDialog`：标题、说明、计数/状态胶囊、`TechUsbKeyList`、底部按钮。顶部说明只保留一行“插入 U 盘后自动解锁；拔出即停止。”底部按钮：`绑定 U 盘`、`刷新`、`删除所选`、`关闭`。

绑定流程：点击“绑定 U 盘”后调用 `UsbKeyWriter.GetRemovableDrives()`；无盘时提示“没有可用的可移动磁盘”；有盘时在列表下方展开一行 `ComboBox`（卷标、盘符、容量）+ `TextBox`（默认卷标，最长 64）+ `确认/取消`。确认后：

1. `CheckUsbKeyAsync(root)`；`!Ok` 显示错误；`Bound` 显示“此 U 盘已绑定，请先删除旧钥匙”。
2. `HasTokenFile` 时用 `TechMessageBox` 确认替换盘上的密钥文件。
3. `UsbKeyWriter.WriteToken(root)`；失败显示中文错误。
4. `RegisterUsbKeyAsync(root, name)`；失败显示错误码对应文案，并提示“盘上的令牌文件已写入，可删除后重试”。
5. 成功后刷新列表。

删除：确认“删除后这把 U 盘将无法解锁本机；盘上的 usb-key.json 仍会保留。”后调用 `DeleteUsbKeyAsync`。

- [ ] **Step 3: 接线控制中心与菜单**

`TrayPopoverForm` 构造函数新增 `Action showUsbKeys`（放在 `showDevices` 后），把 `_nfcAction` 替换为 `_usbAction`（`TechActionGlyph.Drive`，文案“U 盘钥匙”）。`_nfcStrip.Click` 仍打开 NFC 说明。

`ApplyState`：

- `var usbCount = status?.UsbKeyCount ?? 0;`
- `trustCount` 中设备一项改为 `(paired > 0 || usbCount > 0) ? 1 : 0`。
- `_pairedMetric.Caption = "手机 / U盘"; Value = $"{paired} / {usbCount}"`；Tone 在任一大于 0 时用 `TechPalette.Violet`。
- 就绪文案：两者都有 → “手机与 U 盘钥匙已就绪\n锁屏后可选择任一方式解锁”；仅 U 盘 → “U 盘钥匙已绑定\n锁屏后插入 U 盘即可解锁”；仅手机保留现有文案。
- 无钥匙文案改为“先在托盘开启配对模式\n再用手机配对或绑定 U 盘”。
- 凭据缺失/被拒绝文案覆盖两种钥匙。
- `_usbAction.SubText = !online ? "服务离线" : usbCount == 0 ? "插入 U 盘绑定" : $"{usbCount} 支已绑定";`
- `_channelLabel` 在仅 U 盘就绪时用 `"USB KEY READY · TOKEN"`。

`Program.cs`：菜单在“已配对设备…”后加“U 盘钥匙…”，`ShowUsbKeys` 仿照 `ShowDevices` 先 `GetUsbKeysAsync` 再 `ShowDialog`，异常提示“无法读取 U 盘钥匙”；把 `ShowUsbKeys` 传入 `TrayPopoverForm`。

- [ ] **Step 4: 构建**

Run: `& $dotnet build windows\BandKeyTray\BandKeyTray.csproj -c Release`
Expected: 构建成功。

- [ ] **Step 5: 提交**

```powershell
git add windows\BandKeyTray\TechInstrument.cs windows\BandKeyTray\UsbKeysDialog.cs `
    windows\BandKeyTray\TrayPopoverForm.cs windows\BandKeyTray\Program.cs
git commit -m "feat: 增加托盘 U 盘钥匙管理" -m "Co-Authored-By: Claude Code <noreply@anthropic.com>"
```

---

### Task 10: 文档、CI、版本与全量验证

**Files:**
- Create: `docs/usb-key.md`
- Modify: `docs/architecture.md`
- Modify: `docs/security.md`
- Modify: `docs/README.md`
- Modify: `README.md`
- Modify: `docs/release-notes.md`
- Modify: `.github/workflows/ci.yml`
- Modify: `installer/BandKey.iss`
- Modify: `windows/BandKeyService/BandKeyService.csproj`
- Modify: `windows/BandKeyTray/BandKeyTray.csproj`
- Modify: `android/app/build.gradle.kts`
- Modify: `tools/usb_key_test.ps1`（CI dotnet 查找回退，controller ruling）
- Modify: `docs/development.md`、`docs/design/README.md`、`docs/protocol.md`、`docs/protocol-v2-status.md`、`docs/getting-started.md`（当前版本引用同步，controller ruling）

- [ ] **Step 1: 写使用文档**

`docs/usb-key.md` 覆盖：绑定（托盘 → U 盘钥匙 → 绑定）、删除、插入策略（一次插入只触发一次；登录状态插入无效；开机/服务重启需重新插拔；欢迎/锁屏均可）、限制（仅可移动盘；BitLocker 需自动解锁；`diskSerialBound=false` 的“仅卷标识”风险）、丢失处理（立即删除授权）、排障（`service.log` 的 `[usb]` 行、EDR/策略拦截、只读盘）。

- [ ] **Step 2: 更新架构、安全与索引**

- `docs/architecture.md`：组件职责表加 `UsbKeyWatcher`；解锁时序加 U 盘分支；本地命令表加四条命令和 `usbKeyCount`；运行时数据表加 `usb-keys.json` 与令牌文件。
- `docs/security.md`：保护对象表加 U 盘令牌与 `usb-keys.json`；新增“U 盘钥匙安全边界”章节（持有型钥匙、可复制、卷/磁盘标识非密码学证明、CredUI 门禁、丢失处理）；部署建议加“丢失 U 盘立即删除授权”。
- `docs/README.md` 索引加 `usb-key.md`；根 `README.md` 功能列表加一行 U 盘解锁，组件图补 watcher。
- `docs/release-notes.md` 新增 `1.10.0` 变更条目。

- [ ] **Step 3: CI 与版本**

`.github/workflows/ci.yml` 的 Windows job 在 security regression 后增加：

```yaml
      - name: Run USB key probe
        run: dotnet run --project tools/UsbKeyProbe/UsbKeyProbe.csproj -c Release --nologo

      - name: Run USB key integration test
        shell: powershell
        run: powershell -NoProfile -ExecutionPolicy Bypass -File tools/usb_key_test.ps1
```

版本从 `1.9.0` 同步到 `1.10.0`：`installer/BandKey.iss` 的 `AppVersion`、两个 Windows `.csproj` 的 `<Version>`、`android/app/build.gradle.kts` 的 `bandKeyVersionName`；`versionCode` 从 17 改为 18。

CI runner 通过 `actions/setup-dotnet` 把 SDK 放在 PATH；`tools/usb_key_test.ps1` 必须先查用户目录，再回退 `Get-Command dotnet` 与 `%ProgramFiles%\dotnet\dotnet.exe`，并保留 `.NET 10` SDK 校验。

- [ ] **Step 4: 全量构建与测试**

```powershell
$dotnet = "$env:USERPROFILE\.dotnet10\dotnet.exe"
& $dotnet build windows\BandKeyService\BandKeyService.csproj -c Release
& $dotnet build windows\BandKeyTray\BandKeyTray.csproj -c Release
powershell -ExecutionPolicy Bypass -File windows\BandKeyCredentialProvider\build.ps1
& $dotnet run --project tools\UsbKeyProbe -c Release
powershell -ExecutionPolicy Bypass -File tools\usb_key_test.ps1
powershell -ExecutionPolicy Bypass -File tools\pipe_management_test.ps1
powershell -ExecutionPolicy Bypass -File tools\pipe_e2e_test.ps1
python tools\security_regression_test.py
```

Expected：全部 PASS。Android 无代码改动；若本机 Android SDK 可用，再运行 `powershell -ExecutionPolicy Bypass -File android\build.ps1`。

- [ ] **Step 5: 手工验收**

真实 U 盘完成：绑定、锁屏插入解锁、拔出再插再次解锁、钥匙常驻时锁屏不自动解锁、未绑定/复制/只读/BitLocker 盘不触发、手机与 NFC 回归、托盘显示在位/最近使用、CredUI 弹窗不触发。

- [ ] **Step 6: 提交**

```powershell
git add docs/usb-key.md docs/architecture.md docs/security.md docs/README.md `
    docs/release-notes.md docs/superpowers README.md .github/workflows/ci.yml `
    installer/BandKey.iss windows/BandKeyService/BandKeyService.csproj `
    windows/BandKeyTray/BandKeyTray.csproj android/app/build.gradle.kts
git commit -m "docs: 补充 U 盘解锁文档与发布配置" -m "Co-Authored-By: Claude Code <noreply@anthropic.com>"
```

---

## 交付后核对

- 令牌/存储/卷标识/绑定/状态机 probe 覆盖设计 6.13 的纯逻辑用例。
- `usb_key_test.ps1` 覆盖管理命令、重启持久化、完整 `AUTO_UNLOCK` 链路、一次插入一次触发、重插恢复、CredUI 拒绝、旧版 CP 兼容。
- `pipe_management_test.ps1`、`pipe_e2e_test.ps1`、`security_regression_test.py` 无回归。
- 文档与版本四处同步。
