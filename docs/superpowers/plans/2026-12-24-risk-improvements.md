# 风险与改进处理 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 落地上一轮分析中确认的安全与工程改进：`unlock_status` 绑定设备、nonce 重放缓存持久化、发布防 `--dev`、核心状态机单元测试与 CI、Android `MainActivity.kt` 拆分。

**Architecture:** Windows 服务侧只修改 `UnlockOutcomeStore`、`MessageRouter`、`UnlockVerifier`、`Messages` 与 `Program`；测试放在独立 xUnit 项目；Android 侧协议与文件拆分纯移动不改行为；发布脚本前置静态检查。

**Tech Stack:** .NET 10 / C#、xUnit、Kotlin / Jetpack Compose、PowerShell、Python 测试脚本。

**Spec:** `docs/superpowers/specs/2026-12-24-risk-improvements-design.md`

## Global Constraints

- 协议版本保持 `3`，不升 v4；`unlock_status` 新增必填 `deviceId`，缺失或不匹配不保留旧查询回退。
- 不引入 TLS、不改验签算法、不改 ±120 秒时间窗与 300 秒 nonce TTL。
- 不改版本号（`1.11.0`）与 `versionCode 20`。
- 中文文档/提交信息；PowerShell 测试脚本保持 ASCII；四空格缩进。
- 仅移动 Android 代码，不改包名、行为、界面和 Gradle 配置。
- 任何行为变化同步 `docs/protocol*.md`、`docs/security.md` 与 `CLAUDE.md` 中涉及的协议说明。

## Review Focus

- 服务重启后 120 秒窗口内重放同一已验签解锁请求：应被 `replayed_nonce` 拒绝。
- `unlock_status` 不带 `deviceId`、带错误 `deviceId`、或查询 U 盘触发（无归属设备）的请求：不泄露状态，返回 unknown/错误。
- nonce 文件损坏、被截断或目录无写权限：服务仍能正常启动与解锁，不崩溃。
- `build-release.ps1` 在 `installer/` 或托盘启动代码出现 `--dev` 时：发布前失败并指出文件。
- Android 拆分后 NFC、配对、解锁、设置页面行为与资源引用不变，`compileDebugKotlin` 与 `lintDebug` 通过。

---

### Task 1: xUnit 测试项目与 UnlockVerifier nonce 持久化

**Files:**
- Create: `windows/BandKeyService.Tests/BandKeyService.Tests.csproj`
- Create: `windows/BandKeyService.Tests/UnlockVerifierTests.cs`
- Modify: `windows/BandKeyService/UnlockVerifier.cs`
- Modify: `windows/BandKeyService/Program.cs:49`

**Interfaces:**
- Produces: `UnlockVerifier(DeviceStore store, string? nonceFilePath = null)`；`string? nonceFilePath` 为空时保持纯内存行为。
- Consumes: `DeviceStore.Add(string name, string publicKey, string? installId = null)`、`CryptoUtil.VerifySignature`。

- [ ] **Step 1: 创建测试项目**

`BandKeyService.Tests.csproj`：`TargetFramework net10.0`、`IsPackable false`、`Nullable enable`、`ImplicitUsings enable`；包 `Microsoft.NET.Test.Sdk` 17.12.0、`xunit` 2.9.2、`xunit.runner.visualstudio` 2.8.2；`ProjectReference` 指向 `..\BandKeyService\BandKeyService.csproj`。

- [ ] **Step 2: 写失败测试**（`UnlockVerifierTests.cs`）

辅助方法：用 `ECDsa.Create(ECCurve.NamedCurves.nistP256)` 生成密钥，`ExportSubjectPublicKeyInfo()` → Base64 作为公钥，签名 `SignData(UTF8(data), SHA256)` 输出 P1363 Base64（与 `UnlockVerifier` 一致）；`DeviceStore` 用临时文件路径创建并 `Load()`。

测试：
- `ValidRequestAccepted`：正确签名、当前时间戳返回 `(true, "")`。
- `UnknownDeviceRejected` / `BadSignatureRejected` / `TimestampOutsideWindowRejected`（now ± 121 秒，错误码 `timestamp_out_of_range`）。
- `ReplayedNonceRejected`：同一请求第二次返回 `replayed_nonce`。
- `PersistedNonceRejectsAfterRestart`：传 `nonceFilePath`，第一次通过后新建第二个 `UnlockVerifier` 加载同一文件，同请求返回 `replayed_nonce`。
- `ExpiredNoncePrunedOnLoad`：写入 `{ "oldnonce": <now-301> }` 文件后构造，验证 `_nonces` 不保留（可通过再次使用该 nonce 发起合法请求并成功断言），且已通过 nonce 仍被保留。
- `CorruptNonceFileStartsEmpty`：写入非 JSON 文本后构造不抛异常，合法请求通过。

- [ ] **Step 3: 运行测试确认失败**

Run: `& "$env:USERPROFILE\.dotnet10\dotnet.exe" test windows\BandKeyService.Tests\BandKeyService.Tests.csproj -c Release`
Expected: 编译失败（构造函数无两参重载）或 `PersistedNonceRejectsAfterRestart` 失败。

- [ ] **Step 4: 实现持久化**

`UnlockVerifier`：
- 字段改为 `Dictionary<string,long> _nonces` + `object _gate`；常量 `MaxPersistedNonces = 4096`。
- 构造函数：保存路径；若文件存在，`JsonSerializer.Deserialize<Dictionary<string,long>>`，失败时 `ServiceLog.Write` 并置空字典；裁剪 `nowSeconds - ts > NonceTtlSeconds` 的条目。
- `Verify`：在锁内检查 `_nonces.ContainsKey(nonce)` 后加入；新增后裁剪过期与超出 `MaxPersistedNonces` 的最旧条目，然后 `Persist()`。
- `Persist()`：路径为空直接返回；写 `<path>.tmp` 后 `File.Move(tmp, path, true)`；任何异常只 `ServiceLog.Write`，不抛出。

`Program.cs` 第 49 行改为 `new UnlockVerifier(store, Path.Combine(dataDir, "nonces.json"))`。

- [ ] **Step 5: 运行测试确认通过**

Run: 同 Step 3
Expected: 全部 PASS。

- [ ] **Step 6: 提交**

`feat: 持久化解锁 nonce 重放缓存并添加服务端单元测试`

---

### Task 2: `unlock_status` 绑定 deviceId（服务端 + 工具）

**Files:**
- Modify: `windows/BandKeyService/Messages.cs:37`
- Modify: `windows/BandKeyService/UnlockOutcomeStore.cs`
- Modify: `windows/BandKeyService/MessageRouter.cs:181-223`
- Modify: `windows/BandKeyService/UsbKeyWatcher.cs:705`
- Modify: `tools/simulate_phone.py:194-195`
- Test: `windows/BandKeyService.Tests/UnlockOutcomeStoreTests.cs`

**Interfaces:**
- `UnlockStatusRequest(long RequestId, string? DeviceId)`。
- `UnlockOutcomeStore.MarkAccepted(long requestId, string? deviceId)`。
- `UnlockOutcomeStore.Snapshot(long requestId, string? deviceId)`：记录不存在、记录 `DeviceId` 为空、或与参数不一致时返回 `null`；`deviceId` 为空同样返回 `null`。

- [ ] **Step 1: 写失败测试**（`UnlockOutcomeStoreTests.cs`）

- `AcceptedBoundToDeviceIsVisibleToOwner`：`MarkAccepted(1, "dev-a")`，`Snapshot(1, "dev-a")` 返回 `State == Accepted`。
- `OtherDeviceCannotReadStatus`：`Snapshot(1, "dev-b")` 返回 `null`；`Snapshot(1, null)`、`Snapshot(1, "")` 返回 `null`。
- `UsbRecordWithoutDeviceIsNotQueryable`：`MarkAccepted(2, null)` 后 `Snapshot(2, "dev-a")` 返回 `null`。
- `StatesAdvanceMonotonically`：accepted → submitted → succeeded 顺序与 `Completed` 正确；完成后 `MarkSubmitted` 不降级。
- `FailOutstandingMarksPendingFailed`：未完成记录收敛为 `Failed` 且 `Completed`。

- [ ] **Step 2: 运行测试确认失败**

Run: `dotnet test ... --filter UnlockOutcomeStoreTests`
Expected: 编译失败（`MarkAccepted`/`Snapshot` 签名不匹配）。

- [ ] **Step 3: 实现服务端绑定**

- `Messages.cs`：更新 `UnlockStatusRequest` 记录。
- `UnlockOutcomeStore.cs`：`Entry` 增加 `public string? DeviceId`；`Update` 增加可选 `string? deviceId = null`，新条目或 accepted 时写入；`MarkAccepted(long requestId, string? deviceId) => Update(requestId, Accepted, null, false, deviceId)`；`Snapshot(long requestId, string? deviceId)` 在锁内校验归属（`Ordinal` 比较），不匹配返回 `null`。
- `MessageRouter.cs` `Unlock` 分支：`context.Outcomes.MarkAccepted(requestId, request.DeviceId!.Trim());`。
- `MessageRouter.cs` `UnlockStatus` 分支：反序列化后若 `request is null || string.IsNullOrWhiteSpace(request.DeviceId)` → `return Error("bad_request", "缺少 deviceId");`；否则 `context.Outcomes.Snapshot(request.RequestId, request.DeviceId.Trim())`。
- `UsbKeyWatcher.cs:705`：`_outcomes.MarkAccepted(requestId, null);`。
- `tools/simulate_phone.py`：`unlock_status` payload 改为 `{"requestId": request_id, "deviceId": device_id}`。

- [ ] **Step 4: 运行测试确认通过**

Run: `dotnet test windows\BandKeyService.Tests\BandKeyService.Tests.csproj -c Release`
Expected: 全部 PASS。

- [ ] **Step 5: 提交**

`security: 绑定 unlock_status 查询到发起设备`

---

### Task 3: Android 协议增加 deviceId

**Files:**
- Modify: `android/app/src/main/java/com/bandkey/app/ProtocolClient.kt:222-228`
- Modify: `android/app/src/main/java/com/bandkey/app/BackgroundUnlock.kt:202`
- Modify: `android/app/src/main/java/com/bandkey/app/MainActivity.kt:830,957`

**Interfaces:**
- Produces: `ProtocolClient.unlockStatus(requestId: Long, deviceId: String): JSONObject`（payload 含 `requestId`、`deviceId`）。

- [ ] **Step 1: 修改 ProtocolClient**

签名改为 `suspend fun unlockStatus(requestId: Long, deviceId: String)`，payload `JSONObject().put("requestId", requestId).put("deviceId", deviceId)`。

- [ ] **Step 2: 更新调用点**

- `BackgroundUnlock.performUnlock`：循环内 `client.unlockStatus(requestId, deviceId)`（`deviceId` 已在参数中）。
- `MainActivity.awaitUnlockOutcome(client, requestId, deviceId)` 增加 `deviceId` 参数并在调用点传入当前 `deviceId`；`refreshReceiptOutcome` 中调用 `client.unlockStatus(requestId, deviceId)`（`deviceId` 为空时直接 return）。

- [ ] **Step 3: 验证（与 Task 6 一起构建）**

Run: `powershell -ExecutionPolicy Bypass -File android\build.ps1 compileDebugKotlin`
Expected: BUILD SUCCESSFUL（可在 Task 6 后统一运行）。

- [ ] **Step 4: 提交**

`feat: Android 状态查询携带设备标识`

---

### Task 4: 发布脚本防 `--dev`

**Files:**
- Modify: `build-release.ps1`（版本校验之后、查找 dotnet 之前）

**Interfaces:**
- Produces: `function Assert-NoDevReleaseArguments { ... }`，违规时 `throw "Release arguments must not include --dev: <file>"`。

- [ ] **Step 1: 添加函数并调用**

- 扫描 `installer/` 下所有 `.iss`、`.ps1`、`.cmd`、`.txt`（递归），内容匹配 `(?i)--dev\b` 即抛错。
- 扫描 `windows/BandKeyTray/ServiceApi.cs`、`windows/BandKeyTray/Program.cs`，内容匹配 `"--dev"`（忽略大小写）即抛错。
- 在版本一致性检查之后立即调用。

- [ ] **Step 2: 验证**

Run: `powershell -NoProfile -Command "& { [scriptblock]::Create((Get-Content -Raw build-release.ps1)) | Out-Null; 'syntax ok' }"`
Expected: `syntax ok`。另用临时文本验证正则可命中 `--dev`，且当前仓库 `installer/` 无命中。

- [ ] **Step 3: 提交**

`chore: 发布前阻止 --dev 参数进入安装包`

---

### Task 5: AutoUnlockState / UsbVolumeIdentity 测试与 CI

**Files:**
- Create: `windows/BandKeyService.Tests/AutoUnlockStateTests.cs`
- Create: `windows/BandKeyService.Tests/UsbVolumeIdentityTests.cs`
- Modify: `.github/workflows/ci.yml`

**Interfaces:**
- Consumes: `AutoUnlockState(Func<bool> baseReady)`、`UnlockReady`、`RequestAutoUnlock()`、`TryAcknowledge(long)`、`CancelPendingAutoUnlock()`、`MarkPasswordFailed()`、`ClearPasswordFailure()`、`CredentialRejected`；`UsbVolumeIdentity.NormalizeDiskSerial`、`IsUsableDiskSerial`、`IsUnsupportedDiskSerialError`。

- [ ] **Step 1: 新增测试**

`AutoUnlockStateTests`：
- `NotReadyReturnsZero`：`new AutoUnlockState(() => false).RequestAutoUnlock() == 0`。
- `ReadyReturnsIncrementingRequestIds`：`RequestAutoUnlock()` 返回 1、2；`PendingAutoUnlockRequestId == 2`。
- `AcknowledgeClearsPending`：`TryAcknowledge(1)` 为 true，待处理清空，重复 ack 为 false。
- `CancelInvalidatesPending`：`CancelPendingAutoUnlock()` 后 `TryAcknowledge(旧 id)` 为 false。
- `PasswordFailureBlocksReadyUntilCleared`：`MarkPasswordFailed()` 后 `CredentialRejected == true`、`UnlockReady == false`、`RequestAutoUnlock() == 0`；`ClearPasswordFailure()` 后恢复。

`UsbVolumeIdentityTests`：
- `NormalizeDiskSerial`：NUL 截断、空白裁剪、超 64 字符截断。
- `IsUsableDiskSerial`：`"N/A"`/`"UNKNOWN"`/`"00000000"`/`"AAAA"`/`"AB"`/空返回 false；`"ABC123DEF"` 返回 true。
- `IsUnsupportedDiskSerialError`：1、50、87 为 true；5、31、1117 为 false。

- [ ] **Step 2: 本地运行确认通过**

Run: `& "$env:USERPROFILE\.dotnet10\dotnet.exe" test windows\BandKeyService.Tests\BandKeyService.Tests.csproj -c Release`
Expected: 全部 PASS。

- [ ] **Step 3: CI 接入**

`.github/workflows/ci.yml` 的 `windows` job 在 `Build Windows service` 后、`Install Python test dependencies` 前加入：

```yaml
      - name: Run service unit tests
        run: dotnet test windows/BandKeyService.Tests/BandKeyService.Tests.csproj -c Release --nologo
```

- [ ] **Step 4: 提交**

`test: 补充自动解锁状态与 U 盘卷标识单元测试并接入 CI`

---

### Task 6: Android `MainActivity.kt` 拆分为 8 个文件

**Files:**
- Modify: `android/app/src/main/java/com/bandkey/app/MainActivity.kt`（保留 Activity 及生命周期/NFC 部分）
- Create: `android/app/src/main/java/com/bandkey/app/UiModels.kt`
- Create: `android/app/src/main/java/com/bandkey/app/BandKeyScreen.kt`
- Create: `android/app/src/main/java/com/bandkey/app/UnlockScreens.kt`
- Create: `android/app/src/main/java/com/bandkey/app/DevicesScreen.kt`
- Create: `android/app/src/main/java/com/bandkey/app/SettingsScreen.kt`
- Create: `android/app/src/main/java/com/bandkey/app/Overlays.kt`
- Create: `android/app/src/main/java/com/bandkey/app/Messages.kt`

**Interfaces:**
- 所有顶层声明保持名称与签名不变；原 `private` 顶层声明改为 `internal` 以便跨文件调用（`MainActivity` 内私有成员不变）。

- [ ] **Step 1: 按设计文档的文件表切割**

移动范围（以当前行号为准）：`MainActivity.kt` 1-320；`UiModels.kt` 321-382；`BandKeyScreen.kt` 383-1664；`UnlockScreens.kt` 1665-2344；`DevicesScreen.kt` 2345-2695；`SettingsScreen.kt` 2696-3540；`Overlays.kt` 3541-4427；`Messages.kt` 4428-4648。每个新文件添加 `package com.bandkey.app` 与所需 import；删除未使用 import 以避免 lint 失败。注意 `unlockError` 等使用 `RecoveryStep`/`UiError`（`UiModels.kt`），Composable 使用 `PcStatus` 等模型。

- [ ] **Step 2: 构建与 lint 验证**

Run: `powershell -ExecutionPolicy Bypass -File android\build.ps1 compileDebugKotlin`
Run: `powershell -ExecutionPolicy Bypass -File android\build.ps1 lintDebug`
Expected: 均 `BUILD SUCCESSFUL`，无新增 lint error。

- [ ] **Step 3: 提交**

`refactor: 拆分 Android MainActivity 为职责明确的多文件`

---

### Task 7: 文档同步与整体验证

**Files:**
- Modify: `docs/protocol-v2-status.md`
- Modify: `docs/protocol.md`
- Modify: `docs/security.md`
- Modify: `CLAUDE.md`

- [ ] **Step 1: 更新文档**

- `protocol-v2-status.md`：`unlock_status` 请求示例改为 `{ "requestId": 1, "deviceId": "..." }`；说明服务端校验 `requestId` 归属，缺失/不匹配返回 `bad_request` 或 `unknown_request`；补充旧版手机不携带 `deviceId` 会收到 `bad_request`，需升级手机端；新手机对旧服务仍兼容。
- `protocol.md`：解锁/状态章节同步 `unlock_status` 字段。
- `security.md`：解锁安全中补充状态查询绑定发起设备；nonce 缓存持久化到数据目录并在重启后仍拒绝重放。
- `CLAUDE.md`：更新“解锁状态机”段落，注明 `unlock_status` 需匹配发起设备、nonce 缓存落盘 `nonces.json`、以及单元测试命令。

- [ ] **Step 2: 全量验证**

Run（在 `bandkey/`）：

```powershell
$dotnet = "$env:USERPROFILE\.dotnet10\dotnet.exe"
& $dotnet build windows\BandKeyService\BandKeyService.csproj -c Release
& $dotnet build windows\BandKeyTray\BandKeyTray.csproj -c Release
& $dotnet test windows\BandKeyService.Tests\BandKeyService.Tests.csproj -c Release --nologo
python tools\security_regression_test.py
powershell -ExecutionPolicy Bypass -File tools\pipe_management_test.ps1
```

Expected: 构建成功、单元测试与两个回归脚本全部通过。

- [ ] **Step 3: 提交**

`docs: 同步状态查询鉴权与 nonce 持久化说明`
