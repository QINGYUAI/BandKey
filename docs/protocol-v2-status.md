# BandKey 状态查询与最终解锁回执

> 适用版本：`1.11.0` · [文档索引](README.md) · [通信协议](protocol.md) ·
> [安全模型](security.md)

协议 v2 修正的两个状态语义在当前 v3 中保持不变：

1. 手机不能把本地配对记录当作电脑已就绪，必须通过 `status` 查询真实状态。
2. `unlock_result` 只表示请求已验签并投递，最终是否登录成功必须通过 `unlock_status` 查询。

## 状态查询

请求：

```json
{ "type": "status", "payload": { "deviceId": "..." } }
```

响应：

```json
{
  "type": "status_result",
  "payload": {
    "protocolVersion": 3,
    "serverVersion": "1.11.0",
    "pcName": "DESKTOP-ABC",
    "online": true,
    "paired": true,
    "revoked": false,
    "credentialSet": true,
    "credentialRejected": false,
    "credentialProviderConnected": true,
    "isLocked": true,
    "unlockReady": true,
    "serverTime": 1762777890
  }
}
```

字段含义：

| 字段 | 含义 |
| --- | --- |
| `protocolVersion` | 服务端协议版本；当前为 3，状态语义至少需要 2 |
| `pcName` | Windows 计算机名，用于手机端展示真实目标 |
| `paired` | 当前 `deviceId` 是否仍存在于电脑设备列表 |
| `revoked` | 请求携带了 `deviceId` 但电脑已删除该设备 |
| `credentialSet` | 本机是否保存了可用的 Windows 解锁凭据 |
| `credentialRejected` | Windows 是否已拒绝保存的凭据 |
| `credentialProviderConnected` | 锁屏凭据提供程序是否已连接服务 |
| `isLocked` | CP 已连接且上报登录/解锁场景（`CPUS_LOGON`/`CPUS_UNLOCK_WORKSTATION`）；未上报场景的旧版 CP 按兼容放行 |
| `unlockReady` | 当前是否具备尝试解锁的条件 |

## 解锁受理

`unlock` 响应保留 `unlock_result` 类型以兼容旧客户端，但新增明确状态：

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

`accepted=true` 只表示服务端已完成签名校验并把请求交给凭据提供程序。

## 最终结果

手机在拿到 `requestId` 后轮询：

```json
{ "type": "unlock_status", "payload": { "requestId": 1, "deviceId": "..." } }
```

`deviceId` 必填，且必须与发起本次 `unlock` 的设备一致：

- 缺少 `deviceId` 或为空白：返回 `error`，`code=bad_request`、`message=缺少 deviceId`。
- 记录不存在（服务已重启、请求从未发起或已超出保留数量被淘汰），或记录不属于该
  `deviceId`（包括 U 盘触发、没有发起设备的记录）：
  返回 `unlock_status_result`，`state=unknown`、`error=unknown_request`。服务端不区分
  “记录不存在”和“无权查询”，不暴露记录是否存在。超时记录不属于此列：超过 120 秒后
  记录收敛为 `state=failed`、`error=outcome_timeout`，在保留期内仍可查询。

```json
{
  "type": "unlock_status_result",
  "payload": {
    "requestId": 1,
    "state": "succeeded",
    "success": true,
    "error": null,
    "updatedAt": 1762777890123,
    "completed": true
  }
}
```

状态流转：

```text
accepted -> submitted -> succeeded
                      \-> failed
```

- 状态只能单向推进。凭据提供程序可能先于解锁路由回写 `submitted`，服务端不会再把记录降级回 `accepted`。
- `accepted`：服务已验签，等待凭据提供程序处理。
- `submitted`：CP 已完成凭据序列化并交给 Windows。
- `succeeded`：CP 的 `ReportResult` 返回成功。
- `failed`：CP 返回失败，`error` 可能为 `credential_invalid`、`logon_failure`、
  `credential_unreadable`、`component_error`、`component_disconnected`、
  `not_login_scenario`、`outcome_timeout`。
- `unknown`：`error=unknown_request`，表示记录不存在（服务已重启、请求从未发起或已超出
  保留数量被淘汰），或查询设备与发起设备不一致（含 U 盘触发的记录），手机应提示重新
  发起。超时本身不会返回 `unknown`，而是收敛为 `failed`、`error=outcome_timeout`。

手机轮询超时只能显示“已提交，等待 Windows 完成登录”，不能提前展示“已解锁”。

超时后手机保留 `requestId`，用户可通过“刷新最终状态”再次查询。若服务已重启（记录丢失）、
请求从未发起或已超出保留数量被淘汰，或查询设备与发起设备不一致，查询会返回
`state=unknown`、`error=unknown_request`，手机应提示重新发起解锁；仍在保留期内的超时
记录会返回 `state=failed`、`error=outcome_timeout`。
CP 在登录会话切换时可能先断开命名管道，随后才在 `ReportResult` 中得到 Windows
最终结果。因此服务端在 CP 断开后保留 8 秒宽限期，不会立刻把请求标记失败；
CP 同时把最终结果原子写入 `C:\ProgramData\BandKey\outcomes\<requestId>.result`，
服务端在处理 `unlock_status` 时补收该结果。宽限期结束仍无结果时，请求收敛为
`state=failed`，`error=component_disconnected`；超过 120 秒则收敛为 `state=failed`、
`error=outcome_timeout`。

## 设备绑定与客户端兼容

`unlock_status` 的 `deviceId` 校验不改变 `protocolVersion`（仍为 3）：

- 未包含本次改动的旧构建（版本号同为 `1.11.0`）查询 `unlock_status` 不携带 `deviceId`，
  对已升级服务会收到 `bad_request`。旧客户端没有该错误的升级映射，不同界面可能显示
  “解锁失败”，或直接显示原始的“缺少 deviceId”错误文本，即使电脑已实际受理；需要升级
  手机端。
- 新手机对旧服务仍兼容：旧服务忽略 `unlock_status` 中多余的 `deviceId` 字段，按原有
  逻辑返回状态。
- 状态只对发起 `unlock` 的设备可见；U 盘触发的记录没有发起设备，不能通过
  `unlock_status` 查询。

## 旧版服务兼容

新配对需要协议 v3，但已经配对的设备仍可查询支持 v2 的服务。v1.7.0 及更早版本
不认识 `status`，会返回：

```json
{
  "type": "error",
  "payload": { "code": "unknown_type", "message": "未知消息类型: status" }
}
```

手机必须将这种错误识别为“电脑服务版本过旧”，而不是电脑离线。旧版服务同样
不支持 `unlock_status`，手机只能显示“已提交”，并提示升级电脑端后才能确认最终结果。

## 内部管道消息

| 方向 | 消息 | 说明 |
| --- | --- | --- |
| CP → 服务 | `CP_SCENARIO:<cpus>` | 连接后首行上报使用场景；`1`（`CPUS_LOGON`）、`2`（`CPUS_UNLOCK_WORKSTATION`）允许自动解锁，其余拒绝；未上报的旧版 CP 兼容放行 |
| 服务 → CP | `AUTO_UNLOCK:<requestId>` | 投递一次自动解锁请求 |
| CP → 服务 | `AUTO_UNLOCK_ACK:<requestId>` | 已收到请求并触发登录界面刷新 |
| CP → 服务 | `AUTO_UNLOCK_SUBMITTED:<requestId>` | 凭据已完成序列化并提交 |
| CP → 服务 | `UNLOCK_RESULT:<requestId>:success` | Windows 最终登录成功 |
| CP → 服务 | `UNLOCK_RESULT:<requestId>:credential_invalid` | 密码错误 |
| CP → 服务 | `UNLOCK_RESULT:<requestId>:logon_failure` | 其他登录失败 |
| CP → 服务 | `UNLOCK_RESULT:<requestId>:credential_unreadable` | 无法读取 DPAPI 凭据 |
| CP → 服务 | `UNLOCK_RESULT:<requestId>:component_error` | 组件初始化失败 |
| CP → 服务 | `UNLOCK_RESULT:<requestId>:not_login_scenario` | CP 侧场景兜底拒绝，不读取或提交凭据 |

服务端在投递前发现场景已不是登录/解锁时会自行取消请求，以
`not_login_scenario` 结束，不再发送 `AUTO_UNLOCK`。

最终结果除了通过管道发送，还会写入上述结果文件；文件内容是 `success` 或失败
错误码。服务端读取成功后删除文件，避免服务重启后把旧结果误用于新的请求。
