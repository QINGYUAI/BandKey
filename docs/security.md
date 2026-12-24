# 安全模型

BandKey 的目标是把“手机或 NFC 卡持有者”转换为一次 Windows 登录尝试。它不会绕过
Windows 自身的登录校验，也不能替代 Windows Hello PIN。理解下面的信任边界，有助于
正确部署和评估风险。

## 保护对象

| 数据 | 所在位置 | 保护方式 |
| --- | --- | --- |
| 手机 ECDSA 私钥 | Android App 私有存储 | Android Keystore AES-256-GCM 加密 |
| 配对记录 | Android App 私有存储 | Android Keystore 加密 |
| 电脑身份私钥 | `C:\ProgramData\BandKey\server-identity.dat` | DPAPI `LocalMachine` 加密，ACL 限制为 SYSTEM/管理员 |
| NFC 令牌 | 实体卡 + 手机本地 SHA-256 指纹 | 随机 32 字节令牌；手机记录加密 |
| U 盘令牌 | `<盘符>\BandKey\usb-key.json` | 随机 32 字节 secret；卷/磁盘标识绑定 |
| U 盘钥匙授权 | `C:\ProgramData\BandKey\usb-keys.json` | ACL 限制为 SYSTEM/管理员；只保存 secret 的 SHA-256 |
| Windows账户名与密码 | `C:\ProgramData\BandKey\credential.bundle` | DPAPI `LocalMachine` 加密的单一原子文件 |
| 旧版兼容凭据 | `credential.dat` / `username.txt` | DPAPI `LocalMachine`；仅用于升级过渡 |
| 设备授权列表 | Windows 服务数据目录 | ACL 限制为 SYSTEM/管理员 |
| 解锁最终结果 | `C:\ProgramData\BandKey\outcomes` | SYSTEM/管理员 ACL |
| 解锁 nonce 防重放缓存 | `C:\ProgramData\BandKey\nonces.json` | SYSTEM/管理员 ACL；仅保存 nonce 与写入时间（Unix 秒） |

## 信任边界

```text
手机 App
  ├─ 私钥只在手机本地使用
  └─ 每次解锁都生成 nonce/时间戳并签名
           │
           ▼
局域网/BLE/WebSocket 通道（不承载 Windows 密码）
           │
           ▼
BandKeyService（SYSTEM）
  ├─ 验签、校验设备授权、防重放
  ├─ 读取并解密本机 Windows 凭据
  └─ 通过受保护命名管道投递登录请求
           │
           ▼
Credential Provider（LogonUI）
  └─ 构造 Windows 登录凭据并调用系统登录接口
```

## 配对安全

- 配对默认关闭，必须由当前桌面用户在托盘显式开启 5 分钟配对窗口。
- 电脑生成 6 位 PIN，只在托盘显示，不通过手机网络回传，也不写入磁盘。
- PIN 有效期不超过配对窗口，同一配对请求连续输错 5 次会失效；跨请求累计失败会
  触发全局冷却。
- 配对请求按来源和全局速率限速，并限制同时待确认的请求数量；被拒绝的请求不会
  消耗 PIN 或授权记录。
- 电脑生成并持久化独立的 ECDSA P-256 身份密钥，私钥由 DPAPI `LocalMachine`
  加密保存。配对挑战由该私钥签名，手机验证后再显示可用于核对的电脑身份指纹。
- 手机与电脑托盘会显示同一个 16 位指纹（`SHA-256(SPKI)` 前 8 字节）。用户必须
  逐字核对一致，并在手机上显式勾选确认后才能提交 PIN。
- 配对成功响应同样由电脑身份私钥签名，手机验证通过后才保存授权记录。
- 手机生成 ECDSA P-256 密钥对，向电脑提交公钥；私钥不离开手机。
- 手机同时提交持久化的 `installId`，电脑端据此把同一安装实例的重复配对轮换为同一条授权记录，而不是无限追加。
- 配对成功后，电脑只信任该设备公钥对应的签名。
- 删除设备后，原 `deviceId` 的解锁请求会被拒绝。
- 手机解除配对时用当前私钥签名 `revoke:<deviceId>:<nonce>` 撤销电脑端授权；
  电脑离线时票据会排队并在恢复连接后重试。轮换公钥后旧私钥无法撤销新记录。

## 解锁安全

签名原文：

```text
unlock:<deviceId>:<nonce>:<timestamp>
```

- 签名格式为 ECDSA P-256 / SHA-256 的 P1363 `r||s` Base64。
- 服务端校验时间偏差 ±120 秒，并缓存 nonce 5 分钟拒绝重放。缓存持久化到服务数据目录的
  `nonces.json`（原子写入，最多保留 4096 条），服务重启后仍能拒绝同一 nonce 的重放；
  文件缺失或损坏时以空缓存启动，写入失败不阻断解锁。
- `unlock_status` 必须携带发起本次解锁的 `deviceId`，只返回该设备自己的请求状态：
  缺少或为空白返回 `bad_request`；记录不存在、设备不匹配，或记录由 U 盘触发（没有
  发起设备）统一返回 `state=unknown`、`error=unknown_request`，不暴露记录是否存在。
- `deviceId` 绑定是明文比较而非签名认证：查询接口不要求签名，任何能访问服务入口并
  知道 `deviceId` 与 `requestId` 的客户端仍可读取该请求的状态。它只限制正常客户端
  跨设备查询与误用，不构成强身份认证；状态内容不包含密码或凭据材料。
- `method` 和 `keyHint` 只用于展示，不参与授权。
- 只有服务端验签通过、设备仍被授权、凭据可用且 CP 已连接时，请求才会进入投递窗口。
- `UNLOCK_READY` 不代表电脑已锁定，也不代表登录一定成功。

## Windows 凭据

Windows Hello PIN 由 TPM/NGC 管理，第三方 Credential Provider 无法读取或验证。
因此当前实现必须保存 Windows 账户密码：

1. 托盘通过 `BandKeyTrayPipe` 提交凭据。
2. 服务确认管道客户端身份与提交账户一致。
3. 服务使用 `LogonUser` 实际验证密码。
4. 服务把用户名和密码封装为单一版本化载荷，使用 DPAPI `LocalMachine` 加密并
   原子写入 `C:\ProgramData\BandKey\credential.bundle`。
5. 旧版 `credential.dat` / `username.txt` 只作为兼容镜像同步；新凭据提供程序优先
   读取 `credential.bundle`，包损坏时 fail closed，不会回退到可能过期的旧文件。

Windows 或域策略拒绝该密码后，服务会标记 `credentialRejected` 并停止自动解锁，
直到用户在托盘重新保存凭据。

## 本地管理通道

- `BandKeyPipe` 只允许 SYSTEM，供服务与 LogonUI 中的 CP 通信。
- `BandKeyTrayPipe` 校验客户端身份必须匹配当前控制台登录用户。
- 正式服务只保留 `GET /health` 存活检查；旧管理端点仅在 `--dev` 模式开启。
- 安装器在安装完成前将 `C:\ProgramData\BandKey` 和 `outcomes` 的继承权限移除，
  只授权 SYSTEM 与管理员；任何 `icacls` 失败都会中止安装。
- 服务每次启动都会复核数据目录 ACL，并清理旧版遗留的配对 PIN 展示文件。自动
  收紧只允许 `BandKey` 专用目录或 `%TEMP%\bandkey_*` 开发目录，拒绝在共享目录
  上递归修改权限。
- WebSocket、LAN TCP、托盘管道和 CP 管道均使用有界消息读取；WebSocket/LAN/托盘
  另有连接上限，WebSocket/LAN 空闲连接会在 5 分钟后关闭。

管理员和 SYSTEM 本身拥有较高权限，DPAPI `LocalMachine` 不能防御已完全控制本机的
管理员。它主要防止普通用户或其他进程直接读取凭据文件。

## 传输安全边界

- WebSocket、LAN 和 BLE 当前以应用层签名保证授权，不使用自定义 TLS。
- Windows 密码不会通过手机通道传输。
- 解锁消息中的设备 ID、时间戳、状态摘要可能在局域网中被观察。
- 配对挑战、公钥、指纹和 PIN 输入阶段仍通过明文通道传输；指纹核对用于阻止
  主动中间人冒充电脑，但不能替代已认证加密通道。
- 服务端对公网来源直接拒绝，并只对私有地址/回环地址提供 LAN 发现与解锁。
- 防火墙规则只开放专用/域网络和本地子网，部署时不要把电脑网络设为“公用网络”。

## 更新安全边界

- Windows 更新包必须先通过官方 `SHA256SUMS.txt` 的 SHA-256 校验。
- 下载完成后和启动安装器前都会再次校验哈希，并调用 Authenticode
  `WinVerifyTrust` 检查签名链、吊销状态，并固定发布者证书 SHA-256 指纹。
- 未签名安装包默认阻止。仅可在隔离测试环境显式设置
  `BANDKEY_ALLOW_UNSIGNED_UPDATES=1` 临时放行完全未签名的文件；签名损坏、证书
  吊销或发布者不匹配仍会阻止，正式环境不得设置该变量。
- SHA-256 文件与安装包来自同一 GitHub Release，因此必须保护仓库发布权限。

## NFC 安全边界

- 卡片只保存随机令牌，不包含账户、密码、私钥或原始 UID。
- 手机读取卡片后仍需本地匹配令牌并使用配对私钥签名。
- NFC 令牌是静态持有型凭据，可被复制；它不是不可克隆的硬件安全密钥。
- 丢失卡片后应在手机端删除对应钥匙，必要时解除配对并重新绑定。
- 可在锁屏/息屏触发 NFC 的机型，需要额外依赖系统对后台、锁屏和 NFC 的权限控制。

## U 盘钥匙安全边界

- U 盘钥匙是**静态持有型凭据**，与 NFC 卡同级：拿到盘的人可以在登录/锁屏界面
  触发自动登录。它不是不可克隆的硬件安全密钥，也没有 PIN 或二次确认。
- 令牌文件可被复制。服务除 `keyId` 和 secret 的 SHA-256 外，还校验卷 GUID、
  卷序列号以及可用的磁盘序列号，用于阻止把文件复制到另一支盘；这些标识不是
  密码学证明，不能阻止伪造。
- 磁盘序列号不可用时记录 `diskSerialBound=false`，只绑定卷标识。此时换盘会被
  拒绝，但复制整卷镜像并伪造卷序列号属于残余风险；托盘会显示“仅卷标识”。
- 服务只读取固定路径 `<盘符>\BandKey\usb-key.json`，限制 4 KiB，严格校验 JSON，
  拒绝重解析点，只读取已知字段，不执行文件内容。令牌由托盘以当前用户权限写入，
  服务对可移动介质只读。
- 只有凭据提供程序处于 `CPUS_LOGON` / `CPUS_UNLOCK_WORKSTATION` 时才会投递
  自动解锁。CP 通过 `CP_SCENARIO` 上报场景，并在 `OnAutoUnlock` 中再次检查；
  CredUI、PLAP 等场景不会提交保存的 Windows 密码。未上报场景的旧版 CP 按兼容
  行为处理，升级 CP 后必须重启或注销再登录。
- 一次插入只触发一次；拔出不会自动锁屏；服务重启或开机时已在位的 U 盘需要重新
  插拔。
- 删除授权会移除服务端记录并立即拒绝该 `keyId`，但不会擦除已经复制出去的令牌
  文件。丢失 U 盘后应立即在托盘删除授权。

## 当前不提供的保护

- 不提供应用内指纹/人脸二次确认；依赖手机系统锁屏和 App 沙箱。
- 不提供 Windows Hello PIN 或证书登录。
- 不提供互联网远程解锁，也不建议把端口映射到公网。
- 不提供卡片挑战响应或防克隆硬件；实体卡应视为可复制的物理钥匙。
- 不提供多用户共用同一服务实例的隔离；凭据对应托盘当前登录用户。
- 首次配对会认证电脑身份，但手机尚未向电脑提供独立于 PIN 的私钥持有证明。
  配对应在可信局域网或近场环境中完成；不要把设备名称、指纹或 PIN 交给他人核对。
- 指纹核对依赖用户主动比较。如果用户在未查看电脑托盘指纹的情况下直接确认，
  主动中间人防护会失效。
- 状态查询不做签名认证：`unlock_status` 仅按明文 `deviceId` 绑定发起设备，不能阻止
  能观察明文通道并知道 `deviceId`/`requestId` 的客户端查询请求状态。

## 部署建议

1. 为 Windows 账户设置强密码，并保护手机系统锁屏。
2. 只从官方 Release 下载安装包，并校验 `SHA256SUMS.txt`。
3. 不要把 TCP `23234`、`47321`、UDP `47322` 暴露到公网。
4. 丢失手机或卡片后，立即删除对应设备/NFC 钥匙；丢失 U 盘后立即在托盘删除
   U 盘钥匙授权。
5. 更换 Windows 密码后，在托盘重新保存解锁凭据。
6. 定期删除不再使用的已授权设备。
7. 旧版本遗留的无 `installId` 授权记录不会自动合并，确认不再使用后应手动撤销。
