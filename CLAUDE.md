# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## 仓库概览

BandKey 用 Android 手机或 NFC 卡解锁 Windows。Git 仓库根目录是 `bandkey/`；上级目录的
`BandKey-*.apk`、`BandKey-*.exe` 和 `pc-key/` 只是历史产物，不是源码。当前版本
`1.12.1`，协议版本 v3。文档、提交信息和回复使用简体中文。

## 常用命令

均从 `bandkey/` 执行。仓库默认使用 `%USERPROFILE%\.dotnet10\dotnet.exe`（回退
`%USERPROFILE%\.dotnet\dotnet.exe`），构建脚本也按此路径查找。

```powershell
$dotnet = "$env:USERPROFILE\.dotnet10\dotnet.exe"
& $dotnet build windows\BandKeyService\BandKeyService.csproj -c Release
& $dotnet build windows\BandKeyTray\BandKeyTray.csproj -c Release
& $dotnet test windows\BandKeyService.Tests\BandKeyService.Tests.csproj -c Release --nologo
powershell -ExecutionPolicy Bypass -File windows\BandKeyCredentialProvider\build.ps1
powershell -ExecutionPolicy Bypass -File android\build.ps1
powershell -ExecutionPolicy Bypass -File android\build.ps1 assembleRelease
.\build-release.ps1 -SkipAndroid
```

`android\build.ps1` 会自动解析 JDK、Android SDK 和本机代理；Release 构建需要
`android/keystore.properties` 与 keystore（均被 `.gitignore` 忽略）。CP 产物为
`windows\BandKeyCredentialProvider\build\Release\BandKeyCredentialProvider.dll`。

测试脚本直接运行 `windows\BandKeyService\bin\Release\net10.0\BandKeyService.dll`，
因此先构建 Release 服务。服务端核心逻辑（解锁验签与 nonce 持久化、解锁结果状态机、
自动解锁状态、U 盘卷标识）使用 xUnit 单元测试项目 `windows\BandKeyService.Tests`，
“跑单个测试”用 `dotnet test ... --filter FullyQualifiedName~<方法名>`；其余为脚本测试：

```powershell
powershell -ExecutionPolicy Bypass -File tools\e2e_test.ps1
powershell -ExecutionPolicy Bypass -File tools\pipe_e2e_test.ps1
powershell -ExecutionPolicy Bypass -File tools\pipe_e2e_test.ps1 -DropAfterSubmit
powershell -ExecutionPolicy Bypass -File tools\pipe_e2e_test.ps1 -DropWithoutResult
powershell -ExecutionPolicy Bypass -File tools\pipe_management_test.ps1
python tools\lan_smoke_test.py
python tools\security_regression_test.py
```

Python 测试依赖 `pip install cryptography websockets`。测试入口会自动选择空闲端口，
以 `--dev`、`--pipe-suffix`、临时数据目录启动服务，不干扰已安装实例。

BLE 自检：

```powershell
& $dotnet run --project tools\BleProbe -c Release -- --serve
& $dotnet run --project tools\BleProbe -c Release -- --framing
```

CI（`.github/workflows/ci.yml`）在 Windows 上构建服务/托盘/CP，运行服务单元测试
（`dotnet test windows/BandKeyService.Tests/BandKeyService.Tests.csproj -c Release --nologo`）、
`security_regression_test.py`、`UsbKeyProbe` 与 `usb_key_test.ps1`；在 Linux 上运行 Android
`compileDebugKotlin lintDebug`。

## 架构

```text
Android（私钥签名）
  BLE GATT（托盘承载） / LAN TCP / WebSocket ──JSON──▶ BandKeyService (SYSTEM)
                                                        └─ MessageRouter.Handle 统一分发
BandKeyService ──BandKeyPipe 行协议──▶ Credential Provider (LogonUI) ──▶ Windows 登录
BandKeyTray ──BandKeyTrayPipe JSON 命令──▶ BandKeyService（管理、凭据、BLE RPC 转发）
```

- **单一协议入口**：三种手机通道共用 `MessageRouter.Handle`，消息类型在
  `Messages.cs`，传输层只负责分帧。WebSocket 在 `Program.cs`，LAN TCP/UDP 在
  `LanListener.cs`；BLE 不在服务进程中，因为 WinRT `GattServiceProvider` 在
  Session 0 不可用，由托盘 `BandKeyBle/BleUnlockServer.cs` 承载，再经
  `BandKeyTrayPipe` 的 `RPC` 命令转给服务。
- **可信链路**：配对时电脑用持久化的 ECDSA P-256 身份私钥签名挑战/成功响应，手机
  核对 16 位指纹后保存授权；解锁时手机私钥签名 `unlock:<deviceId>:<nonce>:<timestamp>`，
  服务校验设备公钥、±120 秒时间窗和 5 分钟 nonce 缓存；nonce 缓存持久化到数据目录的
  `nonces.json`（重启后仍拒绝重放，损坏时降级为空缓存）。配对窗口必须由托盘显式开启
  5 分钟，PIN 只在电脑显示。相关：`PairingManager.cs`、`ServerIdentity.cs`、
  `UnlockVerifier.cs`、`PairingProtocol.cs`。
- **三条命名管道**：`BandKeyPipe` 仅 SYSTEM，服务与 CP 之间使用行协议
  (`UNLOCK_READY` / `AUTO_UNLOCK` / `AUTO_UNLOCK_ACK` / `AUTO_UNLOCK_SUBMITTED` /
  `UNLOCK_RESULT` / `PASSWORD_FAILED`)；`BandKeyTrayPipe` 使用 JSON `cmd` 命令并校验
  客户端身份必须匹配当前控制台用户；`BandKeyUnlock` 仅保留给旧版 CP。
- **解锁状态机**：`AutoUnlockState` 为一次请求打开 90 秒投递窗口；
  `UnlockOutcomeStore` 维护 `accepted → submitted → succeeded/failed` 单向状态，并在
  `accepted` 时记录发起设备。`unlock_status` 必须携带与发起者一致的 `deviceId`：
  缺失或空白返回 `bad_request`；记录不存在、不匹配或由 U 盘触发（无发起设备）统一返回
  `state=unknown`、`error=unknown_request`。该绑定仅明文比较、不是签名认证，因此不升协议
  版本。CP 断开后有 8 秒宽限期，120 秒无结果收敛为 `outcome_timeout`；CP 还会把结果原子
  写入 `C:\ProgramData\BandKey\outcomes\<requestId>.result` 供服务补收。
  `unlock_result.ok=true` 只表示请求已验签并投递，最终结果必须查 `unlock_status`。
- **凭据**：托盘通过管理管道提交 Windows 账户密码，服务用 `LogonUser` 验证后以
  DPAPI `LocalMachine` 加密写入单一 `credential.bundle`；CP 只读本机文件，包损坏时
  fail closed，不回退旧 `credential.dat`。密码被系统拒绝后 `credentialRejected` 会
  阻止后续自动解锁，直到用户重新保存。
- **Android**：`PairingStore` 用 Keystore AES-256-GCM 加密配对记录；
  “蓝牙”模式按 BLE → LAN TCP 回退，“WiFi”模式直连
  `ws://<主机IP>:23234/bandkey`。`BackgroundUnlock` 是小组件和 NFC 自动解锁共用的
  无界面解锁流程；NFC 卡只存随机令牌，手机本地匹配后再复用签名链路。

手机与电脑之间的 JSON 字段是**线上契约**。修改消息或字段时必须同步：
`windows/BandKeyService/Messages.cs`、`android/.../ProtocolClient.kt`、
`tools/simulate_phone.py`、`tools/pairing_protocol.py` 以及 `docs/protocol*.md`。

运行时数据在 `C:\ProgramData\BandKey`（含 `nonces.json`、`outcomes\`；托盘日志在
`%LOCALAPPDATA%\BandKey\tray.log`）。端口：WebSocket 23234，LAN TCP 47321，
UDP 发现 47322。

## 安全与运行约束

- 后台登录凭据必须是 **Windows 账户密码**。第三方 CP 无法读取 Windows Hello PIN，
  当前也没有证书登录，因此不要把 PIN 当作解锁凭据。
- 设计范围是同机局域网/BLE：入口只接受私有地址和回环地址，不要把端口映射到公网。
  LAN 入口和防火墙规则都只面向本地子网。
- `--dev` 会放宽凭据/CP 检查，并注册旧版 HTTP 管理端点；只用于本机联调。开发数据
  文件放在 `%TEMP%\bandkey_*` 专用目录，配合 `--pipe-suffix` 避免与安装版冲突。
  服务只对 `BandKey` 专用目录或 `%TEMP%\bandkey_*` 自动收紧 ACL。
- 正式 Windows 发布强制 Authenticode 签名并校验发布者证书；未签名包只允许通过
  `build-release.ps1 -AllowUnsignedWindows` 生成，且客户端默认拒绝其更新，除非在
  隔离测试环境设置 `BANDKEY_ALLOW_UNSIGNED_UPDATES=1`。
- 安装/升级 CP 后必须重启或注销再登录，否则 LogonUI 可能继续加载旧 DLL。CP 运行在
  LogonUI 受限上下文，不要增加网络依赖或复杂动画。
- 不要并行执行 `dotnet publish` 与 `ISCC.exe`：安装器读取发布目录，并发会混入
  缺文件或旧文件。
- 发布前同步版本：`installer/BandKey.iss` 的 `AppVersion`、服务/托盘 `.csproj` 的
  `<Version>`、`android/app/build.gradle.kts` 的 `bandKeyVersionName`，并递增
  `versionCode`。`build-release.ps1` 会校验前三处一致。
- 新增 PowerShell 测试脚本尽量保持 ASCII；PowerShell 5.1 对无 BOM 中文脚本较敏感。
  沿用现有四空格缩进与 file-local 格式；协议类型和 JSON 字段名不要随意重命名。

## 文档

`docs/README.md` 是索引。按任务查阅：`architecture.md`（组件与时序）、
`protocol.md` / `protocol-v2-status.md`（消息、签名、管道与最终回执）、
`security.md`（信任边界与凭据）、`development.md`（构建、测试、发布）、
`updates.md`（更新校验）、`nfc.md`（NFC 与厂商限制）、`troubleshooting.md`
（日志与排障）。行为变化时同步更新对应文档。

结构化探索优先使用 `codebase-memory` 技能；涉及多文件结论时回到源码复核。
