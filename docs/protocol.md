# BandKey 通信协议 v3

> 适用版本：`1.12.0` · [文档索引](README.md) · [系统架构](architecture.md) ·
> [安全模型](security.md)

手机（Android）与 Windows 服务（`BandKeyService`）之间使用同一套 JSON 消息与签名
协议，可运行在三种业务传输通道上；UDP 只负责局域网发现。

当前 `protocolVersion` 为 3。v3 只收紧配对握手；`status` 和 `unlock` 的 v2 语义保持
兼容。已经配对的旧客户端仍可对已升级服务发起解锁，但新配对要求手机和电脑端都支持
v3。`unlock_status` 的消息与状态语义保持不变，但服务端要求携带发起设备的
`deviceId`（见下文“查询最终结果”）；1.12.0 之前的旧客户端查询已升级服务会收到
`bad_request`。

| 通道 | 地址 | 编码 | 用途 |
| --- | --- | --- | --- |
| WebSocket | `ws://<主机IP>:23234/bandkey` | JSON 文本帧 | WiFi 手动配置模式 |
| BLE GATT | 服务 UUID `6e400001-...` | NDJSON（`\n` 结尾） | 默认模式，电脑托盘承载 GATT Server |
| LAN TCP | `<主机IP>:47321` | NDJSON（`\n` 结尾） | BLE 失败后的局域网回退 |
| LAN UDP | `<广播地址>:47322` | UTF-8 文本 | 局域网发现电脑 |

BLE 与 LAN 通道都只是替换传输层，消息体、签名与错误码完全一致。

## 信封格式

所有业务消息为 JSON 对象：

```json
{ "type": "<消息类型>", "payload": { "...": "..." } }
```

NDJSON 通道要求每条消息以 `\n` 结尾。当前实现的消息上限：

| 通道 | 上限 |
| --- | --- |
| BLE | 8 KiB |
| LAN TCP | 16 KiB |
| WebSocket | 服务端按分片接收，建议同样控制在 16 KiB 内 |

正常配对和解锁消息远小于上述限制。不要依赖超限消息的截断行为。

## 密码学约定

- 手机授权签名：`ECDSA P-256 / SHA-256`，签名为 **P1363 原始格式**
  （`r||s`，64 字节）的 Base64。
- 电脑身份签名：`ECDSA P-256 / SHA-256`，签名为 **DER/RFC 3279 序列**的 Base64。
- 公钥编码：**SubjectPublicKeyInfo (SPKI) DER** 的 Base64，与 Java/Kotlin 的 `ECPublicKey.encoded`、C# 的 `ECDsa.ExportSubjectPublicKeyInfo()` 互通。
- 防重放：随机 `nonce`（8~128 字符）+ Unix 秒级 `timestamp`。服务端校验时间偏差 ±120 秒，并缓存 nonce 5 分钟；缓存持久化到服务数据目录的 `nonces.json`，服务重启后仍拒绝重放。
- 配对 PIN 与电脑身份指纹共同建立首次信任；后续解锁只依赖手机私钥签名。
- 电脑身份指纹为 `SHA-256(SPKI DER)` 前 8 字节的大写十六进制，按 4 位分组，例如
  `A1B2-C3D4-E5F6-7890`。

## 配对流程

### 1. 发起配对

配对默认关闭。用户必须先在电脑托盘或控制中心点击“配对新设备”，服务才会打开
5 分钟配对窗口。窗口外发送 `pair_request` 会返回 `pairing_closed`。

```json
{
  "type": "pair_request",
  "payload": {
    "deviceName": "Pixel 9 Pro",
    "devicePublicKey": "<base64 SPKI>",
    "installId": "550e8400-e29b-41d4-a716-446655440000",
    "clientNonce": "6f2c7f8423d14fd0a69b9a3c6fbc6a20"
  }
}
```

`clientNonce` 必填，为 32~128 位十六进制字符。它把本次配对挑战绑定到手机当前的
请求，防止旧挑战被重放。没有 `clientNonce` 的客户端会收到
`pairing_upgrade_required`，必须升级手机 App 后重新配对。

`installId` 是手机 App 首次启动时生成并持久化的安装实例标识（1~64 位字母、数字、`-`、`_`），
解除配对不会清除它。电脑端按 `installId` 识别“同一台手机的同一安装实例”：

- 首次配对创建一条授权记录。
- 同一 `installId` 再次配对时，原地轮换公钥并更新 `lastPairedAt`，`deviceId` 与创建时间保持不变，不新增记录。
- 旧版本客户端不发送 `installId`，电脑端仍按公钥去重，并在列表中标记为“旧记录”。

服务端为本次请求生成 6 位 PIN（只在电脑托盘显示、不回传手机），并使用持久化的
电脑身份私钥签名以下原文：

```text
bandkey-pair-challenge-v1
<pairingId>
<clientNonce>
<devicePublicKey>
<serverPublicKey>
```

返回：

```json
{
  "type": "pair_challenge",
  "payload": {
    "pairingId": "…",
    "serverPublicKey": "<base64 SPKI>",
    "serverFingerprint": "A1B2-C3D4-E5F6-7890",
    "serverSignature": "<base64 DER signature>"
  }
}
```

手机必须先完成以下检查，失败时不得显示 PIN 输入框：

1. 用 `serverPublicKey` 的 SPKI 重新计算指纹，必须与 `serverFingerprint` 完全一致。
2. 按上述原文验证 `serverSignature`，签名公钥必须是 `serverPublicKey`。
3. 在手机界面显示指纹，并要求用户逐字核对电脑托盘中的四组指纹。

指纹不一致返回 `pairing_fingerprint_invalid`；签名无效返回
`pairing_server_signature_invalid`。这两种情况都应中止配对并重新发起挑战。

### 2. 手机输入 PIN 确认

```json
{
  "type": "pair_confirm",
  "payload": { "pairingId": "…", "pin": "123456" }
}
```

成功：

```json
{
  "type": "pair_success",
  "payload": {
    "deviceId": "…",
    "deviceName": "Pixel 9 Pro",
    "serverSignature": "<base64 DER signature>"
  }
}
```

手机使用同一个电脑身份公钥验证以下成功原文：

```text
bandkey-pair-success-v1
<pairingId>
<clientNonce>
<deviceId>
```

验证失败时不得保存配对记录，并返回 `pairing_server_signature_invalid`。

PIN 有效期不超过 5 分钟配对窗口；确认成功或过期后失效。错误 PIN 可在有效期内
重试，但同一配对请求连续输错 5 次后会立即失效。服务端还会按来源和全局限制请求
速率、限制同时待确认的请求，并在跨请求累计失败过多时进入约 15 分钟冷却。

配对窗口关闭、请求过于频繁、已有其他待确认请求或进入失败冷却时，分别返回
`pairing_closed`、`pairing_rate_limited`、`pairing_busy`、`pairing_locked`。
客户端版本不支持 v3 配对时返回 `pairing_upgrade_required`。

## 撤销授权

手机解除配对时，用当前私钥签名撤销请求，通知电脑删除对应授权记录：

```text
revoke:<deviceId>:<nonce>
```

请求：

```json
{
  "type": "device_revoke",
  "payload": {
    "deviceId": "…",
    "nonce": "随机串",
    "signature": "<base64 P1363>"
  }
}
```

成功：

```json
{
  "type": "device_revoke_result",
  "payload": { "removed": true }
}
```

- `nonce` 用于绑定单次撤销签名；撤销本身按设备记录删除，重复请求会因记录不存在返回 `unknown_device`。
- 只有当前仍有效的设备公钥能撤销记录。重新配对轮换公钥后，旧私钥的撤销请求会返回 `bad_signature`。
- 记录不存在时返回 `unknown_device`，客户端按“已不存在”处理即可。
- 电脑离线或版本过旧时，手机会保存待撤销票据，并在之后每 60 秒重试；撤销成功后清除本地密钥。

## 解锁流程

手机对以下字符串做 UTF-8 编码后签名：

```text
unlock:<deviceId>:<nonce>:<timestamp>
```

请求：

```json
{
  "type": "unlock",
  "payload": {
    "deviceId": "…",
    "nonce": "随机串",
    "timestamp": 1730000000,
    "signature": "<base64 P1363>",
    "method": "nfc",
    "keyHint": "BK-NFC ··· 8F2A"
  }
}
```

- `method` 可选，值为 `phone` 或 `nfc`；缺省按 `phone` 处理。
- `keyHint` 可选，仅在手机本地 NFC 验签成功后附带，格式为 `BK-NFC ··· XXXX`。
- 两者只用于电脑端展示最近解锁方式，不参与授权。Windows 仍只信任 `signature`、`nonce` 与 `timestamp` 的校验结果。
- NFC 由手机读取卡片并在手机本地匹配令牌，电脑不需要 NFC 读卡器；签名原文不包含 `method` 或 `keyHint`。

服务端验签通过、凭据可用且凭据提供程序已连接时，返回：

```json
{
  "type": "unlock_result",
  "payload": {
    "ok": true,
    "error": null,
    "requestId": 1,
    "accepted": true,
    "completed": false,
    "state": "accepted"
  }
}
```

`requestId` 单调递增。它只表示请求已投递；最终登录结果需继续查询 `unlock_status`。

### 查询最终结果

```json
{ "type": "unlock_status", "payload": { "requestId": 1, "deviceId": "…" } }
```

- `deviceId` 必填，必须与发起本次 `unlock` 的设备一致；缺少或为空白时返回 `error`
  （`bad_request`）。
- 记录不存在（服务已重启、请求从未发起或已超出保留数量被淘汰）、属于其他设备或由
  U 盘触发（无发起设备）时，返回 `unlock_status_result` 且 `state=unknown`、
  `error=unknown_request`，不暴露记录是否存在。
- 超时记录不会被当作不存在：超过 120 秒后收敛为 `state=failed`、`error=outcome_timeout`，
  在保留期内仍可查询。
- 状态流转、响应字段与客户端兼容性见 [protocol-v2-status.md](protocol-v2-status.md)。

## 托盘状态接口

托盘的 `GET_STATUS` 命名管道命令返回最近一次成功投递的解锁摘要（旧版 `GET /status` 仅保留在 `--dev` 开发模式）：

```json
{
  "ready": true,
  "credentialSet": true,
  "pairedCount": 1,
  "isLocked": true,
  "usbKeyCount": 1,
  "lastUnlockMethod": "nfc",
  "nfcKeyHint": "BK-NFC ··· 8F2A",
  "nfcLastUsedAt": 1762777890123
}
```

| 字段 | 说明 |
| --- | --- |
| `isLocked` | CP 已连接且上报登录/解锁场景（`CPUS_LOGON`/`CPUS_UNLOCK_WORKSTATION`）；未上报场景的旧版 CP 按兼容放行 |
| `usbKeyCount` | 已绑定的 U 盘钥匙数量 |
| `lastUnlockMethod` | 最近成功投递的方式：`phone`、`nfc` 或 `usb` |
| `nfcKeyHint` | 最近一次 NFC 验签通过的钥匙展示指纹 |
| `nfcLastUsedAt` | 最近一次 NFC 成功投递的 Unix 毫秒时间 |

`lastUnlockMethod`、`nfcKeyHint`、`nfcLastUsedAt` 只保存在服务进程内存中，服务重启后清空；被拒绝、未锁定或未投递的请求不会更新它们。Windows 控制中心只展示该摘要，NFC 钥匙与 U 盘钥匙的管理分别在手机端和托盘完成。

### 解锁时序

```text
手机 App
  └─ unlock 请求（私钥签名）
       └─ BandKeyService 验签 + 防重放
            ├─ 检查已配对设备、DPAPI 凭据、CP 连接与登录场景
            ├─ AutoUnlockState 打开 90 秒投递窗口
            └─ BandKeyPipe: AUTO_UNLOCK:<requestId>
                 └─ Credential Provider
                      ├─ 读取 DPAPI 凭据
                      ├─ 调用 KerbInteractiveLogon
                      ├─ BandKeyPipe: AUTO_UNLOCK_ACK:<requestId>
                      ├─ BandKeyPipe: AUTO_UNLOCK_SUBMITTED:<requestId>
                      └─ BandKeyPipe: UNLOCK_RESULT:<requestId>:success|failed
```

CP 在非登录场景收到 `AUTO_UNLOCK` 时先回 `AUTO_UNLOCK_ACK`，再回
`UNLOCK_RESULT:<requestId>:not_login_scenario`，不读取也不提交保存的密码。

如果系统拒绝保存的 Windows 密码，CP 回写 `PASSWORD_FAILED`。服务进入 `credentialRejected` 状态，停止后续自动解锁，直到用户在托盘重新保存并验证密码。

`AUTO_UNLOCK` 只在 CP 处于 `CPUS_LOGON` / `CPUS_UNLOCK_WORKSTATION` 时投递；非登录场景下 `UNLOCK_READY` 广播为 `false`，服务端也会在投递前取消请求并以 `not_login_scenario` 结束。未上报场景的旧版 CP 按旧行为兼容放行。`UNLOCK_READY` 只表示“已配对且凭据可用”或“当前处于 90 秒投递窗口”，不代表电脑一定处于锁屏状态；真正的解锁仍要求手机对每次请求做私钥签名。

## 错误响应

```json
{ "type": "error", "payload": { "code": "bad_signature", "message": "解锁请求被拒绝" } }
```

错误码：

| code | 含义 |
| --- | --- |
| `bad_request` | 缺少字段或参数无效 |
| `bad_json` | JSON 解析失败 |
| `bad_key` | 公钥格式无效 |
| `unknown_type` | 未知消息类型 |
| `pairing_closed` / `pairing_rate_limited` / `pairing_busy` / `pairing_locked` | 未开启配对窗口、请求限速、待确认请求已满或失败冷却中 |
| `unknown_pairing` / `wrong_pin` / `pairing_expired` | 配对不存在、PIN 错误或 PIN 已过期 |
| `unknown_device` | 设备未配对或已被删除 |
| `timestamp_out_of_range` | 时间戳非法或超出 ±120 秒 |
| `invalid_nonce` / `replayed_nonce` | nonce 非法或已使用 |
| `bad_signature` | 签名验证失败 |
| `no_credential` | 尚未保存 Windows 解锁凭据 |
| `password_invalid` | 保存的密码已被 Windows 拒绝 |
| `computer_not_locked` | 电脑未锁定、CP 未连接或不在登录/解锁场景 |
| `unlock_not_ready` | 当前没有可用的自动解锁条件 |
| `internal` | 服务端内部错误 |

## 局域网发现

Android 向 UDP `47322` 广播：

```text
BANDKEY_DISCOVER
```

服务端仅对私有地址/回环地址响应：

```json
{
  "event": "BANDKEY_PC",
  "name": "DESKTOP-ABC",
  "port": 47321,
  "addresses": ["192.168.1.10"]
}
```

手机以响应报文的源地址建立 TCP 连接。发现报文本身不授予任何权限，后续仍需正常配对与签名。

## 服务端内部管道

### BandKeyPipe（服务 ↔ 凭据提供程序）

双向、按行文本，ACL 仅允许 `SYSTEM`（管理员不参与 Winlogon 读取）：

| 方向 | 消息 | 说明 |
| --- | --- | --- |
| 服务 → CP | `UNLOCK_READY:true` / `UNLOCK_READY:false` | 凭据与配对状态变化时广播；非登录场景固定为 `false` |
| CP → 服务 | `CP_SCENARIO:<cpus>` | 连接后首行上报使用场景；`1`（`CPUS_LOGON`）、`2`（`CPUS_UNLOCK_WORKSTATION`）允许自动解锁，其余拒绝；未上报的旧版 CP 兼容放行 |
| 服务 → CP | `AUTO_UNLOCK:<requestId>` | 投递一次自动解锁请求；仅登录/解锁场景 |
| CP → 服务 | `AUTO_UNLOCK_ACK:<requestId>` | 确认收到请求并触发登录界面刷新 |
| CP → 服务 | `AUTO_UNLOCK_SUBMITTED:<requestId>` | 凭据已完成序列化并提交给 Windows |
| CP → 服务 | `UNLOCK_RESULT:<requestId>:<result>` | Windows 最终登录结果；非登录场景回 `not_login_scenario` |
| CP → 服务 | `PASSWORD_FAILED` | Windows 拒绝保存的密码 |

### BandKeyTrayPipe（托盘 ↔ 服务）

双向、按行 JSON，ACL 允许 `SYSTEM` / 管理员全权限、已认证用户读写（开发模式放宽为全权限）：

保存凭据：

```json
{ "cmd": "SAVE_CREDENTIAL", "domain": "DESKTOP-ABC", "username": "alice", "password": "…" }
```

响应：

```json
{ "event": "CREDENTIAL_SAVED", "success": true, "error": "" }
```

服务会做三层校验后再写入：

1. 管道客户端身份必须与提交的 Windows 账户一致（`GetImpersonationUserName`）。
2. 使用 `LogonUser` 实际验证账户密码。
3. 将用户名和密码封装为单一版本化载荷，通过 `DPAPI LocalMachine` 加密后原子
   写入 `C:\ProgramData\BandKey\credential.bundle`；旧文件仅作升级兼容镜像。

读取状态：

```json
{ "cmd": "GET_STATUS" }
```

```json
{
  "event": "STATUS",
  "ready": true,
  "credentialSet": true,
  "credentialRejected": false,
  "credentialProviderConnected": true
}
```

一次读取状态和当前配对请求（托盘轮询使用，避免每次轮询建立两条管道）：

```json
{ "cmd": "GET_SNAPSHOT" }
```

```json
{
  "event": "SNAPSHOT",
  "status": {
    "event": "STATUS",
    "ready": true,
    "credentialSet": true,
    "credentialRejected": false,
    "credentialProviderConnected": true
  },
  "pairing": {
    "deviceName": "我的手机",
    "pin": "284196",
    "createdAt": "2026-11-11T08:00:00+00:00",
    "expiresAt": "2026-11-11T08:05:00+00:00"
  }
}
```

`pairing` 在没有待确认请求时为 `null`。托盘每个请求使用独立管道连接，服务端回复后
立即关闭；不要再通过轮询 `IsConnected` 维持连接。

U 盘钥匙管理（令牌文件由托盘直接写入盘上，以下命令只管理系统侧授权）：

| 命令 | 请求 | 响应契约 |
| --- | --- | --- |
| `LIST_USB_KEYS` | `{ "cmd": "LIST_USB_KEYS" }` | `{ "event": "USB_KEYS", "keys": [{ "keyId", "name", "volumeLabel", "driveLetter", "present", "diskSerialBound", "createdAt", "lastUsedAt" }] }`；盘符和 `present` 按卷 GUID 实时匹配 |
| `CHECK_USB_KEY` | `{ "cmd": "CHECK_USB_KEY", "driveRoot": "E:\\" }` | `{ "event": "USB_KEY_CHECK", "ok", "bound", "keyId", "name", "hasTokenFile", "driveLetter", "volumeLabel", "error" }`；非可移动卷 `error=not_removable`，身份读取瞬时失败 `error=read_error` |
| `REGISTER_USB_KEY` | `{ "cmd": "REGISTER_USB_KEY", "driveRoot": "E:\\", "name": "…" }` | `{ "event": "USB_KEY_REGISTERED", "success", "error", "key": { …, "volumeSerial" } }`；`error` 可为 `not_removable`、`token_missing`、`token_invalid`、`read_error`、`limit_reached`、`write_failed` |
| `DELETE_USB_KEY` | `{ "cmd": "DELETE_USB_KEY", "keyId": "…" }` | `{ "event": "USB_KEY_DELETED", "success", "error" }`；不存在时 `error=not_found`，不修改盘上令牌 |
| `USB_TEST_REPLUG` | `{ "cmd": "USB_TEST_REPLUG" }` | 仅 `--dev --usb-test-root`：清除插入状态并立即检测一轮、唤醒事件循环，`{ "event": "USB_TEST_REPLUG_RESULT", "success", "error" }`；生产模式返回 `not_available` |

U 盘令牌格式、绑定限制与插入策略见 [usb-key.md](usb-key.md)。

### BandKeyUnlock（旧版兼容）

单向管道，服务在每次自动解锁请求时写入一行 `UNLOCK\n`。仅用于兼容旧版凭据提供程序；新版优先使用 `AUTO_UNLOCK` + ACK 链路。

## 安全边界与限制

- 第三方 Credential Provider **无法读取或验证 Windows Hello PIN、指纹或人脸**。因此后台解锁凭据必须是 Windows 账户密码，托盘界面会明确提示“不是 PIN”。
- 凭据只保存在本机，使用 DPAPI `LocalMachine` 加密；不会通过网络发送。
- 局域网 TCP、UDP 发现和 WebSocket 入口都只接受私有地址与回环地址，公共网络来源会被拒绝。
- 所有解锁请求都必须通过 ECDSA 私钥签名与 nonce/时间戳校验，重放请求会被拒绝。
