# U 盘解锁设计（方案 A）

- 日期：2026-12-08
- 状态：已确认
- 范围：Windows 服务、托盘与凭据提供程序（场景门禁与文案）；Android 不改
- 结论：新增与手机、NFC 并列的 U 盘解锁入口，复用现有自动解锁链路

## 1. 意图与成功标准

BandKey 目前通过手机（BLE/LAN/WebSocket）或 NFC 卡发起解锁。本功能增加第三种并列方式：
用户在锁屏界面插入一支已绑定的 U 盘，服务识别后复用现有 `AutoUnlockState` 投递窗口，
由凭据提供程序提交已保存的 Windows 凭据。

它不是替代方案，手机、NFC、配对协议和凭据存储格式都保持不变。

成功标准：

- 锁屏后插入已绑定 U 盘，通常 2–3 秒内自动提交登录；慢速盘读取最多重试约 10 秒，最终状态与手机解锁一致。
- 未绑定、复制到其他盘、已拔出、BitLocker 锁定或策略禁止的盘不会触发，也不会影响正常登录。
- 托盘可以绑定、查看、删除 U 盘钥匙；钥匙列表显示在位状态和最近使用时间。
- 手机与 NFC 行为不回归；Android 客户端不需要升级。

## 2. 目标、非目标与反目标

### 目标

- 托盘绑定可移动 U 盘；服务识别插入并触发自动解锁。
- 尽可能复用 `AutoUnlockState`、`BandKeyPipe`、CP 和 `UnlockOutcomeStore`。
- 绑定信息持久化、可撤销；读取失败时静默忽略。
- 明确文档化“持有型物理钥匙”的安全边界。

### 非目标

- 不做锁屏 PIN，不做 U 盘参与凭据解封（方案 B/C 不进入本期）。
- 不支持 `DriveType.Fixed` 的移动硬盘/固态盘、网络卷、无盘符挂载卷。
- 不在 U 盘拔出时自动锁屏。
- 不修改 Android 客户端，不新增手机 wire protocol 消息。
- 不追求热插拔毫秒级响应；2 秒轮询足够。

### 反目标

- 让未绑定或已撤销的 U 盘解锁。
- 在硬件标识可用时，让复制到另一支盘的密钥文件解锁。
- 钥匙常驻电脑时，每次锁屏都自动解锁。
- 在 CredUI、PLAP 等非登录场景自动提交保存的 Windows 凭据。
- 因 U 盘读取失败而阻塞、崩溃或破坏正常登录。

## 3. 约束

- 服务以 LocalSystem 常驻；CP 连接和上报的 usage scenario 是当前唯一的“已锁屏/可解锁”信号。
- CP 在 LogonUI / CredUI 中加载，运行在受限环境；本期增加场景上报与自身门禁并改文案，
  不增加网络或复杂交互。
- 自动解锁要求已保存且未被系统拒绝的 Windows 密码。
- `C:\ProgramData\BandKey` 已由安装器和服务收紧 ACL，只允许 SYSTEM/管理员。
- 可移动介质内容是不可信输入：限长、严格解析、不跟随重解析点、不执行任何内容。
- 现有测试没有单元测试框架；工具脚本放在 `bandkey/tools/`。

## 4. 备选方案

| 方案 | 做法 | 取舍 |
| --- | --- | --- |
| A（选） | 服务监听可移动卷，读取卷上的令牌文件，复用自动解锁 | 改动最小；安全边界与 NFC 相同；不碰手机协议和凭据格式 |
| B | U 盘参与 `credential.bundle` 解封 | 凭据格式、CP、丢盘恢复都要改；服务解锁时仍需明文凭据，U 盘密钥同样可复制，收益有限 |
| C | U 盘只存 PIN 加密的密钥，CP 增加 PIN 输入框 | 丢盘风险最低；CP 要新增输入控件、密钥派生和失败处理，工作量明显更大 |

选 A：触发链路与手机完全同构，所有校验在服务侧完成，失败可以静默忽略；符合“一种并列方式，不是替代”。
C 保留为后续可选增强，不影响 A 的令牌格式和存储。

## 5. 总体流程

### 5.1 绑定

```text
用户选择可移动盘
  → 托盘生成 keyId + 32 字节 secret
  → 托盘写入 <盘符>\BandKey\usb-key.json
  → 托盘调用 REGISTER_USB_KEY { driveRoot, name }
  → 服务校验盘类型、读取令牌、计算卷/磁盘标识和 SHA-256
  → 服务写入 usb-keys.json，刷新 AutoUnlock 基础状态
  → 托盘刷新钥匙列表
```

### 5.2 解锁

```text
U 盘插入（锁屏、CP 已连接）
  → 服务轮询发现新可移动卷
  → 读取并校验令牌、keyId、secret 哈希、卷标识
  → AutoUnlockState.RequestAutoUnlock()
  → AUTO_UNLOCK:<requestId> → CP 读取 DPAPI 凭据并提交 Windows 登录
  → ACK / SUBMITTED / UNLOCK_RESULT 沿用现有链路
```

## 6. 详细设计

### 6.1 令牌文件

路径固定为：

```text
<DriveRoot>\BandKey\usb-key.json
```

内容：

```json
{
  "v": 1,
  "type": "bandkey-usb-key",
  "keyId": "32 个小写十六进制字符",
  "secret": "32 字节随机数的 base64url 编码",
  "createdAt": "2026-12-08T12:00:00Z"
}
```

校验规则：

- 文件不超过 4096 字节；超过直接忽略。
- `v == 1`，`type == "bandkey-usb-key"`。
- `keyId` 必须匹配 `^[0-9a-f]{32}$`。
- `secret` 必须能按 base64url 解码为 32 字节。
- 忽略未知字段；缺少必填字段、编码错误或长度不符都拒绝。
- 读取前检查文件和 `BandKey` 目录均不是重解析点；只读固定路径，不扫描其他文件。
- 不执行、不加载、不解析文件中的任何其他内容。

不采用 ECDSA 的原因：私钥同样以明文放在可移动介质上，复制文件即可复制签名能力；
本地物理钥匙场景下签名不增加防复制能力。256 位随机令牌 + SHA-256 哈希更简单，
比较时使用固定时间比较。后续若加 PIN，可把 `secret` 改为 PIN 加密的私钥。

### 6.2 卷与磁盘标识

绑定记录包含：

```text
keyId, name, volumeLabel, secretSha256, volumeGuid, volumeSerial,
 diskSerial, diskSerialBound, createdAt, lastUsedAt
```

- `volumeGuid`：`GetVolumeNameForVolumeMountPointW` 返回的 `\\?\Volume{...}\`，作为主标识；
  盘符变化不影响，重新格式化会变化。
- `volumeSerial`：`GetVolumeInformationW` 返回的卷序列号。
- `diskSerial`：通过卷句柄 `IOCTL_STORAGE_GET_DEVICE_NUMBER` 找到物理盘号，再打开
  `\\.\PhysicalDriveN`，用 `IOCTL_STORAGE_QUERY_PROPERTY`（`StorageDeviceProperty`）
  读取 `STORAGE_DEVICE_DESCRIPTOR.SerialNumberOffset`；去除首尾空格和 NUL，最长 64 字符。
- 序列号“可用”的判定：长度 4–64；至少包含一个字母或数字；不能全为同一字符；
  不能是纯零/纯空白；拒绝常见占位值（`N/A`、`NA`、`NONE`、`UNKNOWN`、`DEFAULT`、
  `USB`、`DISK`、`STORAGE`，大小写不敏感）。不满足时记录 `diskSerialBound=false`，
  只绑定卷标识，并在托盘显示“仅卷标识”。
- 不要求磁盘序列号在记录之间全局唯一：同一物理盘的不同分区可能共享同一个序列号；
  这里用它防的是“换一支盘”，不是做全局身份。
- 托盘在钥匙详情里对 `diskSerialBound=false` 显示“仅卷标识”，提示复制整卷镜像的残余风险。

匹配要求：`keyId` + `secretSha256` + `volumeGuid` + `volumeSerial` 全部一致；
`diskSerialBound=true` 时还要求 `diskSerial` 一致。任一项不一致即忽略该盘。

一个卷只保留一条记录；最多 16 条。重新格式化后卷标识变化，需要重新绑定。

### 6.3 持久化

服务数据目录新增：

```text
C:\ProgramData\BandKey\usb-keys.json
```

格式：

```json
{
  "version": 1,
  "keys": [
    {
      "keyId": "…",
      "name": "KINGSTON",
      "volumeLabel": "KINGSTON",
      "secretSha256": "…",
      "volumeGuid": "\\\\?\\Volume{…}\\",
      "volumeSerial": "1A2B3C4D",
      "diskSerial": "…",
      "diskSerialBound": true,
      "createdAt": "2026-12-08T12:00:00Z",
      "lastUsedAt": null
    }
  ]
}
```

写入方式与 `DeviceStore` 一致：临时文件 + `File.Replace`，保留 `.bak`；加载失败时回退备份，
两边都不可读则使用空列表并写日志，不阻塞服务启动。文件受现有数据目录 ACL 保护。

### 6.4 绑定流程

1. 托盘打开“U 盘钥匙”对话框，枚举 `DriveType.Removable && IsReady` 的卷，显示卷标、盘符和容量。
2. 用户选择卷、确认名称（默认卷标，最长 64 字符）。
3. 托盘调用 `CHECK_USB_KEY { driveRoot }`：
   - 服务校验 `driveRoot` 是可移动卷根目录；
   - 返回 `{ ok, bound, keyId, name, hasTokenFile, driveLetter, volumeLabel }`。
   - 已绑定：托盘提示“此 U 盘已绑定，请先删除旧钥匙”，不写盘。
   - 有令牌文件但未绑定：托盘确认“继续会替换盘上的密钥文件”，用户确认后继续。
4. 托盘生成 `keyId`（16 字节随机数的十六进制）和 `secret`（32 字节随机数），
   原子写入 `BandKey\usb-key.json`（`FileMode.Create`、`WriteThrough`、刷新到磁盘），
   写入前拒绝重解析点路径。
5. 托盘调用 `REGISTER_USB_KEY { driveRoot, name }`。
6. 服务重新校验盘类型和令牌，计算哈希、卷/磁盘标识与卷标，按 `volumeGuid` 替换旧记录
   （正常流程下已被第 3 步拦住），写入存储，调用 `AutoUnlock.NotifyBaseStateChanged()`，
   返回完整钥匙信息（含当前盘符和在位状态）。
7. 托盘刷新列表和状态。

为什么由托盘写盘：避免 SYSTEM 向可移动介质写文件，减少 junction/重解析点被利用的风险。
托盘以当前控制台用户权限运行，且它本来就会把 Windows 密码提交给服务，写入一个固定格式的
令牌文件不新增信任边界。服务对可移动介质只读。

失败处理：U 盘只读、BitLocker 锁定、组策略禁止、磁盘已满、文件被占用等返回明确错误，
不留下服务端记录。若写盘成功但登记失败，旧绑定可能已失效；托盘提示用户重新执行绑定，
或删除盘上的 `usb-key.json`。

### 6.5 插入检测与触发策略

新增 `UsbKeyWatcher`，使用 `PeriodicTimer` 每 2 秒：

1. 枚举可移动、已就绪的卷根，获取 `volumeGuid`。
2. 维护 `_present`（当前在位）和 `_consumed`（本次插入已处理）两个集合。
3. 对每个新出现的卷：
   - 加入 `_present`；
   - 如果 `pipes.IsUnlockScenarioActive == false`（未锁屏、CP 未连接或非登录场景），
     加入 `_consumed`，本次不触发；
   - 如果凭据不可用、`CredentialRejected` 或已有待处理自动解锁，加入 `_consumed`，不触发；
   - 否则读取令牌、查找记录并校验；读取遇瞬时失败时进入 6.5.2 的重试，暂不消费；
     通过后调用 `AutoUnlockState.RequestAutoUnlock()`，记录 `Outcomes.MarkAccepted`、
     `Activity.RecordUsb(name)`、`UsbKeyStore.Touch(keyId)`，加入 `_consumed`；
     返回 0 时只写日志，同样加入 `_consumed`，避免下一轮重复尝试。
   - 同一轮发现多个新卷时最多触发一次，其余加入 `_consumed`，避免叠加请求。
4. 卷消失时从 `_present` 和 `_consumed` 移除；再次插入会重新成为新卷。

策略细节：

- **一次插入只触发一次**。钥匙拔出前不会因为轮询或 CP 重连再次触发。
- 钥匙在已登录状态下插入不会被处理；之后再锁屏也不会触发，必须重新插拔。
- 服务启动时已经插着的钥匙按“在位但已处理”对待，不触发；开机后需要在锁屏界面重新插拔一次。
- 未锁屏/CP 未连接时插入不触发；锁屏界面出现后再插入即可。
- 不增加“U 盘拔出自动锁屏”。
- 轮询周期 2 秒；无用户可配置项。

#### 6.5.1 登录场景门禁

CP 可能被 LogonUI（`CPUS_LOGON`、`CPUS_UNLOCK_WORKSTATION`）或 CredUI（`CPUS_CREDUI`）、
PLAP 等场景加载。只有 `CPUS_LOGON` 和 `CPUS_UNLOCK_WORKSTATION` 允许自动解锁；其他场景
不得把保存的 Windows 密码提交给凭据弹窗。

- CP 连上 `BandKeyPipe` 后先上报 `CP_SCENARIO:<cpus>`；服务据此维护
  `IsUnlockScenarioActive`。
- 未上报场景的旧版 CP 按旧行为允许，保证服务先升级、CP 尚未重启时不破坏手机解锁。
- 服务在 `AUTO_UNLOCK` / `UNLOCK_READY` 投递前检查 `IsUnlockScenarioActive`；手机
  `unlock` 请求也改用该判断，错误仍为 `computer_not_locked`。
- CP 自身在 `OnAutoUnlock` 再检查一次 `UsageScenario()`；非登录场景先回
  `AUTO_UNLOCK_ACK:<id>` 再回 `UNLOCK_RESULT:<id>:not_login_scenario`，不提交凭据。
  这是对“场景行尚未到达”的竞态兜底。
- 欢迎/登录界面与锁屏界面共用触发规则；本期不做“当前账户必须与保存凭据一致”的匹配，
  账户不匹配时沿用现有 `PASSWORD_FAILED` / `credentialRejected` 行为。

#### 6.5.2 失败分类与重试

读取令牌和卷标识时区分确定性失败与瞬时失败：

- 确定性失败（立即消费，本次插入不再重试）：文件/目录不存在、JSON 或令牌格式错误、
  keyId 不存在、哈希或卷标识不匹配、卷不是可移动类型、凭据不可用、凭据已被拒绝、
  已有待处理自动解锁、CP 未连接或不在登录/解锁场景。
- 瞬时失败（在本次插入内有限重试）：`IsReady` 抖动、文件共享冲突、`IOException`、
  `UnauthorizedAccessException`、设备 IO 超时。每次 2 秒轮询重试，最长 10 秒（约 5 次）；
  超时后消费并写 `[usb] ignored ... reason=read_timeout`，用户需要重新插拔。

实现要求：

- 设备读取不在轮询循环里同步执行。每个卷最多一个探测任务；用 `Task.Run` +
  `WaitAsync(2s)` 限制单次等待，超时视为瞬时失败。
- 探测任务未结束时，后续轮询跳过该卷，不重复启动任务，避免挂起的设备 IO 堆积线程。
- 超时任务无法强制终止，作为后台任务被放弃；服务停止时只取消轮询循环，不等待挂起 IO。
- 重试计时和探测结果可注入假时钟/假 IO，便于 probe 覆盖。

#### 6.5.3 已处理状态的重置

- `_present` / `_consumed` 只属于 watcher 运行时；服务启动时枚举当前可移动卷，
  同时放入两个集合，**不触发**。开机或服务在锁屏时重启，都需要重新插拔一次。
- 拔出卷会从两个集合移除；再次插入重新成为新卷。
- `REGISTER_USB_KEY` / `DELETE_USB_KEY` 不重置 `_consumed`。在已登录状态下删除再绑定
  同一支盘后，仍需重新插拔才能在下次锁屏触发；这与“一次插入只触发一次”保持一致。
- 验收中的“重新绑定并重新插拔后恢复”指重新插拔后能解锁，不指下一次锁屏自动生效。

### 6.6 状态与并发

- 触发只调用 `AutoUnlockState.RequestAutoUnlock()`，不绕过 `MessageRouter` 的状态机。
- 与手机解锁共用 90 秒窗口和 `UnlockOutcomeStore`；手机仍可用 `unlock_status` 查询自己的请求。
- U 盘触发不产生手机可见的消息，也不需要 Android 轮询。
- `UsbKeyStore` 内部加锁；读写与注册/删除并发安全。
- watcher 的设备读取在独立任务中执行并带超时；轮询循环不被挂起的 U 盘 IO 阻塞。
- 服务停止时 watcher 通过取消令牌退出，不等待可能挂起的设备 IO。

### 6.7 服务端改动清单

新增：

- `windows/BandKeyService/UsbKeyToken.cs`：令牌解析、校验、SHA-256、固定时间比较。
- `windows/BandKeyService/UsbKeyStore.cs`：记录模型、原子读写、增删查、`Touch`、数量上限。
- `windows/BandKeyService/UsbVolumeIdentity.cs`：`UsbVolume` 模型、`IUsbVolumeSource`、
  真实可移动卷枚举、卷 GUID/序列号、磁盘序列号 P/Invoke 与可用性判定。
- `windows/BandKeyService/UsbKeyEnrollment.cs`：盘根校验、读取令牌、计算标识与卷标、生成记录。
- `windows/BandKeyService/UsbKeyWatcher.cs`：轮询、插入状态机、瞬时失败重试、异步探测。
- `windows/BandKeyService/TestUsbVolumeSource.cs`：仅在 `--dev --usb-test-root` 下使用的
  伪卷源，合成 GUID/序列号/卷标，供测试脚本和 probe 使用。

修改：

- `CommandLine.cs`：新增仅用于测试的 `--usb-test-root <path>`（只在 `--dev` 下生效）。
  该目录被当作唯一的伪可移动卷，使用合成 GUID/序列号/卷标；生产模式忽略此参数。
- `Program.cs`：加载 `UsbKeyStore`；`AutoUnlockState` 的 `baseReady` 改为
  `(store.Devices.Count > 0 || usbKeys.Count > 0) && (dev || credentials.IsUsable)`；
  创建并启动 watcher；停止时释放。
- `PipeServer.cs`：
  - 构造函数接收 `UsbKeyStore`；
  - 新增 `LIST_USB_KEYS`、`CHECK_USB_KEY`、`REGISTER_USB_KEY`、`DELETE_USB_KEY`；
  - 新增仅 `--dev` 可用的 `USB_TEST_REPLUG`，让测试卷重新成为“新插入”，用于配合假 CP
    覆盖完整 `AUTO_UNLOCK` 链路；
  - 解析 `CP_SCENARIO:<cpus>`，新增 `IsUnlockScenarioActive`；`UNLOCK_READY` 和
    `AUTO_UNLOCK` 只对登录/解锁场景投递；
  - `BuildStatusResponse()` 增加 `usbKeyCount`；`isLocked` 改用 `IsUnlockScenarioActive`；
  - 注册/删除后调用 `AutoUnlock.NotifyBaseStateChanged()`。
- `MessageRouter.cs`：手机 `unlock` 和 `status_result.ready` 的就绪判断改用
  `IsUnlockScenarioActive`；`status_result.isLocked` 使用该值，`providerConnected`
  仍表示管道是否连接。
- `UnlockActivityState.cs`：新增 `RecordUsb(string name)`，把最近方式记为 `usb`。
- 凭据提供程序：
  - `BandKeyCredentialProvider.cpp`：`StatusText()` 文案；
  - `BandKeyCredential::Advise` / `PipeClient`：连接后上报 `CP_SCENARIO:<cpus>`；
  - `BandKeyCredential::OnAutoUnlock`：非登录/解锁场景回 `not_login_scenario`，不提交。

不改：

- `Messages.cs` 与手机 wire protocol；`status_result` 不增加 U 盘字段（`isLocked` 的语义按场景门禁调整）。
- `CredentialBundle` / `CredentialStore` / `Dpapi`。
- `DeviceStore`、`PairingManager`、`UnlockVerifier`。
- LAN/WebSocket/BLE 监听与防火墙规则。
- Android 代码。

### 6.8 托盘改动

新增：

- `windows/BandKeyTray/UsbKeysDialog.cs`：钥匙列表、绑定、删除。
- `windows/BandKeyTray/UsbKeyWriter.cs`：枚举可移动盘、生成令牌、写盘、调用服务。

修改：

- `ServiceApi.cs` / `TrayPipeClient.cs`：`GetUsbKeysAsync`、`CheckUsbKeyAsync`、
  `RegisterUsbKeyAsync`、`DeleteUsbKeyAsync`；`ServiceStatus` 增加 `UsbKeyCount`。
- `LIST_USB_KEYS` 返回 `{ keyId, name, volumeLabel, driveLetter, present,
  diskSerialBound, createdAt, lastUsedAt }`；`driveLetter`/`present` 由服务在响应时
  枚举当前可移动卷并按 `volumeGuid` 匹配得到，不在存储里保存过期盘符。
- 钥匙列表行显示名称、卷标/盘符（不在位时显示“未插入”）、绑定日期和最近使用时间；
  `lastUnlockMethod` 不再额外渲染到主面板，避免重复信息。
- `TrayPopoverForm.cs`：
  - 把信息性的“NFC 钥匙”动作卡替换为“U 盘钥匙”；NFC 状态继续由现有 NFC 条展示，
    点击 NFC 条仍打开原说明（保留信息入口，减少重复卡片）。
  - 动作副标题：无钥匙时“插入 U 盘绑定”，有钥匙时“N 支已绑定”。
  - 指标卡改为“手机 / U盘”，值显示 `手机数 / U盘数`。
  - 就绪文案区分仅有手机、仅有 U 盘、两者都有；凭据缺失和凭据被拒绝的文案同步覆盖 U 盘。
  - `_trustRing` 的计数条件改为 `paired > 0 || usbKeyCount > 0`。
- `Program.cs`：托盘菜单增加“U 盘钥匙…”，并接线对话框。

界面遵循现有 `TechTheme` / `DevicesDialog` 的视觉语言；不增加大段说明文字，选择盘符时
只显示卷标、盘符、容量和必要的一行状态。

绑定对话框流程：

1. 顶部是已绑定钥匙列表（名称、卷标/盘符、绑定日期、是否仅卷标识）。
2. “绑定 U 盘”按钮：枚举可移动盘；没有可用盘时禁用并显示一行提示。
3. 选择后显示名称输入框和确认按钮；`CHECK_USB_KEY` 拦截已绑定卷。
4. 成功后就地刷新；失败显示服务返回的错误码对应文案。

删除只删除服务端授权；`usb-key.json` 留在盘上，服务不再接受。需要彻底清理时用户可手动删除文件。

### 6.9 凭据提供程序场景门禁与文案

`StatusText()`：

- 已收到投递：`已收到解锁授权，正在解锁…`
- 就绪：`等待手机或 U 盘解锁`
- 未就绪：`未检测到可用钥匙`

场景门禁：

- `Advise` 启动管道时把 `UsageScenario()` 通过 `CP_SCENARIO:<cpus>` 上报；`PipeClient`
  在连接成功后发送第一行，避免 `SendLine` 在连接前丢失。
- `OnAutoUnlock` 仅在 `CPUS_LOGON` / `CPUS_UNLOCK_WORKSTATION` 下接受；其他场景先回
  `AUTO_UNLOCK_ACK:<id>` 结束投递窗口，再回 `UNLOCK_RESULT:<id>:not_login_scenario`；
  不设置 `authorized_`，不调用 `NotifyCredentialsChanged`。
- 旧版 CP 不发场景行；服务按“未知但允许”处理，保持升级兼容。
- 非法或未知的场景值按“非登录”处理；只有明确上报 LOGON/UNLOCK 才允许自动解锁。
- 不区分具体触发方式，因为 `OnAutoUnlock` 只收到 requestId。
- 账号与保存凭据不匹配时不做额外匹配，沿用 Windows 登录失败和 `PASSWORD_FAILED`。
- CP 更新后仍需重启/注销才能让 LogonUI 加载新 DLL，沿用现有发布说明。

### 6.10 状态、日志与活动

- `GET_STATUS` / `GET_SNAPSHOT` 增加 `usbKeyCount`，托盘据此渲染；手机 `status_result` 不变。
- `lastUnlockMethod` 支持 `usb`；`UnlockActivityState` 保留 NFC 字段不变。
- `isLocked` 使用 `IsUnlockScenarioActive`；`providerConnected` 仍表示管道连接。
- 服务日志（`service.log`）：
  - `[usb] enrolled key=<id8> volume=<guid> diskSerialBound=<bool>`
  - `[usb] replaced key=<id8> volume=<guid>`
  - `[usb] triggered key=<id8> request=<requestId>`
  - `[usb] ignored key=<id8> reason=<reason>`
  - `[usb] removed key=<id8>`
  - 不记录 secret、哈希或完整磁盘序列号。
- 触发成功不弹托盘通知；状态响应保留 `lastUnlockMethod`，钥匙列表显示 `lastUsedAt`。

### 6.11 安全分析

保护对象与威胁：

| 威胁 | 结果 | 缓解 |
| --- | --- | --- |
| 捡到/偷走 U 盘 | 持有者可解锁 | 与 NFC 相同的持有型钥匙；托盘删除授权；文档建议单独保管 |
| 复制 `usb-key.json` 到另一支盘 | 若无硬件绑定则可解锁 | 校验卷 GUID、卷序列号、磁盘序列号；不满足即拒绝 |
| 复制整卷镜像并伪造卷序列号 | 可能绕过卷绑定 | 磁盘序列号可用时仍会不匹配；无磁盘序列号时属于残余风险，文档说明 |
| 欢迎/登录界面插入 | 按已保存凭据自动登录 | 与手机一致；凭据无效时走现有 `PASSWORD_FAILED` / `credentialRejected` |
| CredUI/PLAP 凭据弹窗 | 保存的密码被提交给第三方应用 | CP 上报场景并拒绝非登录场景；服务不投递 `AUTO_UNLOCK` |
| 慢速/挂起 U 盘 | 轮询线程被阻塞 | 异步探测 + 2 秒单次超时 + 10 秒总重试；不阻塞其他卷 |
| 恶意 U 盘内容 | 解析漏洞/任意文件读取 | 固定路径、4 KB 上限、严格 JSON、拒绝重解析点、只读、不执行 |
| 重放令牌 | 本地重放 | 令牌是静态持有型凭据，和 NFC 卡一致；没有新增网络入口 |
| 托盘被恶意进程冒充 | 注册恶意钥匙 | 沿用 `BandKeyTrayPipe` 的当前控制台用户校验；托盘本来就能提交 Windows 凭据，不新增权限 |
| 多用户共用一台电脑 | 其他本地用户可管理解锁方式 | 与现有配对模型一致，`security.md` 已有的“不提供多用户隔离”继续适用 |
| 服务读取可移动介质被 EDR/策略阻止 | 无法绑定或解锁 | 记录日志、静默失败；文档给出排查项 |
| BitLocker To Go 锁定 | 读不到令牌 | 忽略；文档建议使用未加密或自动解锁的 U 盘 |
| 反复插拔 | 频繁触发 | 一次插入只触发一次；同一轮最多一个请求 |

明确边界：

- U 盘钥匙是**可复制的物理钥匙**，不是不可克隆的硬件令牌；卷/磁盘序列号绑定不是密码学证明。
- `diskSerialBound=false`（全零、占位值、固件不提供序列号）时只防“换一支盘”，
  防不住整卷镜像克隆；界面和文档都会标出这一弱化。
- 欢迎/登录界面与锁屏界面共用同一触发规则；本期只做场景门禁，不做账户匹配。
- 自动解锁只允许 `LOGON` / `UNLOCK_WORKSTATION`；CredUI、PLAP 等场景即使 CP 已连接也不触发。
- 本期没有 PIN；丢失 U 盘后应立即在托盘删除授权。
- CP 升级后未重启/注销的窗口内，旧 CP 仍没有场景门禁；发布说明必须强调重启/注销。
- 已完全控制本机的管理员/SYSTEM 仍然可以绕过；与现有 DPAPI 模型一致。
- 删除授权不会擦除已经复制出去的令牌文件；硬件绑定是主要缓解。

### 6.12 失败与边界处理

- 盘符变化：按 `volumeGuid` 跟踪，不受影响。
- 重新格式化：卷 GUID/序列号变化，旧记录失效，需要重新绑定。
- 多分区/多把钥匙：一个卷一条记录；同一轮最多触发一把。
- 读卡器无介质：`IsReady=false`，跳过。
- USB 移动硬盘报告 `Fixed`：本期不支持，文档说明。
- 服务重启/快速启动：启动时在位的钥匙不触发；需要在锁屏界面重新插拔。
- 已登录时删除再绑定同一支盘：不重置 `_consumed`；重新插拔后生效。
- 欢迎/登录界面：CP 连接后与锁屏同样触发；按已保存凭据提交。
- CredUI/PLAP：CP 已连接但 `IsUnlockScenarioActive=false`，手机和 U 盘都不触发。
- 慢速盘/杀毒扫描：令牌暂时不可读时在 10 秒内重试；超时后本次插入作废，重新插拔。
- 磁盘序列号为全零/占位值：按 `diskSerialBound=false` 处理，托盘显示“仅卷标识”。
- 解锁过程中拔出 U 盘：请求已投递，CP 继续完成；结果按现有状态机回传。
- 钥匙文件损坏或被修改：哈希不匹配，忽略并记录原因。
- `usb-keys.json` 损坏：回退 `.bak`；两者都不可读时使用空列表，不崩溃。
- 凭据被系统拒绝：与手机一致，停止自动解锁，直到用户重新保存凭据。
- 注册时磁盘序列号不可用：允许绑定，标记 `diskSerialBound=false`，界面提示“仅卷标识”。

### 6.13 测试

新增 `tools/UsbKeyProbe`（C# 控制台，复用纯逻辑类；若依赖过多再抽 classlib）：

- 令牌：合法、版本/类型错误、keyId 格式错误、secret 长度错误、超大文件、畸形 JSON、重解析点。
- 存储：新增/替换/删除/上限/原子重载/备份回退。
- 校验：哈希不匹配、卷 GUID 不匹配、卷序列号不匹配、磁盘序列号不匹配、
  `diskSerialBound=false` 的回退。
- 插入状态机（注入假卷源、假时钟、假 IO）：锁屏插入触发一次、继续轮询不重复、
  拔出再插触发、未锁屏插入不触发、已有待处理请求不触发、无效记录不触发、
  多卷同时出现只触发一次、瞬时 IO 失败在 10 秒内重试后成功、持续失败后消费、
  探测超时不阻塞下一轮其他卷。
- 磁盘序列号可用性：全零、全同字符、空白、`N/A`、过短都判为不可用；
  合法序列号和 `diskSerialBound=false` 的回退路径。

新增 `tools/usb_key_test.ps1`：

- 以 `--dev --usb-test-root <临时目录>` 启动服务，使用独立 `--pipe-suffix` 和临时数据目录。
- `LIST_USB_KEYS` 为空；写入测试令牌；`CHECK_USB_KEY` 返回未绑定；`REGISTER_USB_KEY` 成功；
  再次注册同卷按替换处理；`DELETE_USB_KEY` 后为空；`GET_STATUS.usbKeyCount` 正确；
  重启服务后记录仍在；非法根目录被拒绝。
- `LIST_USB_KEYS` 的 `volumeLabel`、`driveLetter`、`present`、`lastUsedAt` 与测试卷一致；
  `USB_TEST_REPLUG` 后配合假 CP 覆盖 `AUTO_UNLOCK` → `UNLOCK_RESULT`，生产模式返回错误；
  重新插拔后可以再次触发，未插拔时不重复。
- 假 CP 先发 `CP_SCENARIO:3`（CredUI）时，手机 `unlock` 和 `USB_TEST_REPLUG` 都不产生
  `AUTO_UNLOCK`；发 `CP_SCENARIO:2`（锁屏）时正常产生；不发场景行时保持旧版兼容。
- 脚本保持 ASCII，沿用现有 PowerShell 测试的启动/清理模式。

手工验证：

- 真实 U 盘绑定；锁屏后插入解锁；拔出再插再次解锁。
- 未绑定盘、复制到另一支盘的令牌、只读盘、BitLocker 盘不触发。
- 钥匙常驻时锁屏不自动解锁；重新插拔后可以。
- 手机、NFC 解锁回归；托盘状态和日志正确。

CI：

- 构建服务、托盘、CP 不变。
- 将 `tools/usb_key_test.ps1` 加入 Windows CI（不依赖真实 U 盘）。
- Android 侧不需要新增测试。

### 6.14 文档与发布

- 新增 `docs/usb-key.md`：绑定/删除、插入策略、丢失处理、限制与排障。
- 更新 `docs/architecture.md`：组件职责、解锁时序、本地命令、运行时数据文件。
- 更新 `docs/security.md`：资产表、信任边界、U 盘章节、残余风险、部署建议。
- 更新 `docs/README.md` 索引和根 `README.md` 的功能列表。
- `docs/protocol.md` / `protocol-v2-status.md` 不改：手机 wire protocol 没有变化。
- 发布时按 `AGENTS.md` 同步 `installer/BandKey.iss`、两个 Windows `.csproj`、
  `android/app/build.gradle.kts` 的版本号；功能本身不需要 Android 代码改动。
- 安装器不需要新增服务、端口或防火墙规则；CP 重新构建后随包安装。

## 7. 已决定与留给实现者

已决定：

- 采用方案 A；不做 PIN；仅支持可移动卷。
- 令牌文件由托盘写、服务只读。
- 一次插入只触发一次；服务启动时已在位的钥匙不触发。
- 2 秒轮询；同一轮最多一个触发。
- 不修改手机协议和凭据格式。
- 锁屏与欢迎/登录界面使用同一触发规则；服务只允许 LOGON/UNLOCK_WORKSTATION，
  拒绝 CredUI/PLAP；不做账户匹配。
- 瞬时读取失败在本次插入内最多重试 10 秒；确定性失败立即消费。
- 磁盘序列号使用长度/字符/占位值校验；不满足时只绑定卷标识。
- `LIST_USB_KEYS` 的盘符/在位状态由服务实时计算；存储只保留卷标。
- 删除/重新绑定不重置已插入状态；重新插拔后生效。
- `--usb-test-root` 使用合成卷标识；`USB_TEST_REPLUG` 仅开发模式可用。

留给实现者：

- 磁盘序列号 P/Invoke 的结构体布局与失败回退细节。
- WinForms 对话框的具体排版与 `TechTheme` 控件选择。
- 测试 probe 采用源码包含还是新建 classlib。
- 日志措辞、错误码命名和托盘文案的最终微调。
- 版本号同步与发布节奏。

## 8. 验收标准

- 已绑定 U 盘在锁屏界面插入后，Windows 成功解锁，`unlock_status` 等价结果达到 `succeeded`。
- 未绑定、复制、只读、BitLocker、策略阻止的盘不触发且不报错。
- 托盘可绑定、列出、删除 U 盘钥匙；钥匙列表显示在位状态和最近使用时间。
- 删除授权后，重新插入不再解锁；重新绑定并重新插拔后恢复。
- CredUI 等非登录场景不触发，第三方凭据弹窗拿不到保存的密码。
- 一次插入只触发一次；拔出再插可再次触发；常驻时不重复触发。
- 手机、NFC 解锁和配对流程无回归。
- 新测试脚本、文档和版本检查完成。

## 9. 待确认

- 无阻塞项。以下行为按本期决定执行，若不符合预期请在确认设计时提出：
  - 开机/服务重启时已经插着的钥匙不触发，需要在锁屏界面重新插拔一次。
  - 控制中心用“U 盘钥匙”替换信息性“NFC 钥匙”卡片；NFC 说明仍可从 NFC 条进入。
  - 顺带增加 CP 场景门禁：只在 LOGON/UNLOCK_WORKSTATION 接受自动解锁，避免保存的
    Windows 密码被第三方 CredUI/PLAP 凭据弹窗取走；这会多改 CP 十余行，手机解锁也受益。

## 10. builder check 处理记录

| 问题 | 处理 |
| --- | --- |
| 欢迎/登录界面是否触发 | 新增最小 CP 场景上报；LOGON/UNLOCK 允许，CredUI/PLAP 拒绝；不做账户匹配 |
| `LIST_USB_KEYS` 字段 | 服务实时计算盘符/在位，存储保留卷标；列表显示最近使用 |
| 瞬时失败与挂起 IO | 确定性失败立即消费；瞬时失败 10 秒内重试；异步探测 + 超时 |
| `diskSerial` 可用性 | 长度/字符/占位值校验；不满足则仅卷标识 |
| consumed 重置与重绑 | 不重置；重新插拔后生效；启动时种入两个集合 |
| `--usb-test-root` | 合成卷标识；仅开发模式；`USB_TEST_REPLUG` 覆盖完整链路 |
