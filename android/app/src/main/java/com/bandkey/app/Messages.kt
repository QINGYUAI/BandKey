package com.bandkey.app

import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale

internal fun pairingError(raw: String): String = when {
    raw.contains("pairing_upgrade_required") ->
        "手机或电脑端版本过旧，请把两端都升级到支持电脑身份指纹的新版后重新配对"
    raw.contains("pairing_fingerprint_invalid") ->
        "电脑身份指纹不一致，配对已中止；请检查是否连接到了正确的电脑"
    raw.contains("pairing_server_signature_invalid") ->
        "电脑身份签名验证失败，配对已中止；请检查网络环境后重试"
    raw.contains("pairing_closed") -> "请先在电脑托盘选择“配对新设备”，再回到手机重试"
    raw.contains("pairing_rate_limited") -> "配对请求过于频繁，请稍等几分钟后重试"
    raw.contains("pairing_busy") -> "电脑已有其他配对请求，请在托盘重新开启配对模式"
    raw.contains("wrong_pin") -> "PIN 不正确，请核对电脑托盘中的 6 位数字"
    raw.contains("pairing_locked") -> "配对错误次数过多，已暂时锁定，请稍后重试"
    raw.contains("pairing_expired") -> "PIN 已过期，请重新发送配对请求"
    raw.contains("unknown_pairing") -> "配对已失效，请重新发起配对"
    raw.isBlank() -> "配对失败，请检查电脑端服务状态"
    else -> "配对失败：${humanMessage(raw)}"
}

internal fun unlockError(raw: String): UiError {
    val code = raw.substringBefore(':').trim().ifBlank { "unknown" }.take(48)
    return when {
        raw.contains("unknown_device") -> UiError(
            title = "设备授权已失效",
            message = "电脑端已删除这台手机，当前私钥不能继续解锁。",
            steps = listOf(
                RecoveryStep("重新配对", "在电脑托盘确认设备列表，然后回到手机重新配对。"),
                RecoveryStep("检查电脑端", "确认没有误删当前设备，或先恢复电脑端服务。"),
                RecoveryStep(
                    "保存新私钥",
                    "重新配对会生成新密钥；升级后的电脑端会为同一安装实例轮换原授权记录。"
                )
            ),
            code = code
        )
        raw.contains("unlock_failed:credential_invalid") ||
            raw.contains("unlock_failed:logon_failure") -> UiError(
            title = "Windows 登录失败",
            message = "电脑已收到解锁请求，但 Windows 拒绝了保存的凭据。",
            steps = listOf(
                RecoveryStep("更新解锁凭据", "在电脑托盘重新保存当前 Windows 账户密码。"),
                RecoveryStep("确认账号类型", "Microsoft 账号、域账号或仅 PIN 账号可能需要额外配置。"),
                RecoveryStep("查看 cp.log", "如密码正确仍失败，请检查 C:\\ProgramData\\BandKey\\cp.log。")
            ),
            code = code
        )
        raw.contains("unlock_failed:credential_unreadable") -> UiError(
            title = "无法读取解锁凭据",
            message = "Windows 登录组件无法解密本机保存的凭据，通常与权限或系统账户变更有关。",
            steps = listOf(
                RecoveryStep("重新保存凭据", "在电脑托盘重新输入当前 Windows 账户密码。"),
                RecoveryStep("检查目录权限", "确认 C:\\ProgramData\\BandKey 仅允许 SYSTEM 与管理员访问。"),
                RecoveryStep("重启后重试", "如凭据文件损坏，重启电脑后重新保存并再次解锁。")
            ),
            code = code
        )
        raw.contains("unlock_failed:component_error") ||
            raw.contains("unlock_failed:component_not_connected") ||
            raw.contains("unlock_failed:component_disconnected") -> UiError(
            title = "解锁组件中断",
            message = "凭据提供程序在提交登录前断开，Windows 没有完成登录。",
            steps = listOf(
                RecoveryStep("重新锁定电脑", "按 Win + L 让登录界面重新加载解锁组件。"),
                RecoveryStep("重启服务", "在电脑托盘或服务管理器中重启 BandKeyService。"),
                RecoveryStep("重新尝试", "回到手机后再次发起解锁请求。")
            ),
            code = code
        )
        raw.contains("unlock_failed:outcome_timeout") -> UiError(
            title = "等待解锁结果超时",
            message = "电脑已收到请求，但 Windows 在限制时间内没有返回最终登录结果。",
            steps = listOf(
                RecoveryStep("确认电脑状态", "查看电脑是否已经进入桌面；如果仍停留在锁屏，请重新发起解锁。"),
                RecoveryStep("重新锁定电脑", "按 Win + L 让登录组件重新加载，再重试一次。"),
                RecoveryStep("检查电脑端", "查看 C:\\ProgramData\\BandKey\\cp.log 是否有对应的 UNLOCK_RESULT 记录。")
            ),
            code = code
        )
        raw.contains("bad_signature") -> UiError(
            title = "签名校验失败",
            message = "电脑无法验证这台手机的签名，设备密钥可能已损坏。",
            steps = listOf(
                RecoveryStep("重新配对", "删除本机配对记录后重新生成设备密钥。"),
                RecoveryStep("检查系统时间", "确认手机和电脑时间相差不超过 2 分钟。"),
                RecoveryStep("重试", "重新配对完成后再发起解锁。")
            ),
            code = code
        )
        raw.contains("timestamp_out_of_range") -> UiError(
            title = "设备时间不同步",
            message = "手机与电脑时间相差超过允许范围，请求被拒绝。",
            steps = listOf(
                RecoveryStep("开启自动时间", "在手机和电脑上开启自动设置日期与时间。"),
                RecoveryStep("重新同步", "等待系统完成时间同步后再试。"),
                RecoveryStep("重新解锁", "返回主页重新发起请求。")
            ),
            code = code
        )
        raw.contains("replayed_nonce") -> UiError(
            title = "请求已被使用",
            message = "这次解锁请求已经提交过，电脑拒绝了重复请求。",
            steps = listOf(
                RecoveryStep("重新发起", "返回主页后再次点击解锁，手机会生成新的随机数。"),
                RecoveryStep("不要重复点击", "等待电脑返回最终结果后再操作。"),
                RecoveryStep("检查网络", "连接不稳定时请靠近电脑或切换到局域网。")
            ),
            code = code
        )
        raw.contains("computer_not_locked") -> UiError(
            title = "电脑当前未锁定",
            message = "解锁请求只在锁屏状态生效。请先锁定电脑，再回到手机上重试。",
            steps = listOf(
                RecoveryStep("在电脑上锁屏", "按 Win + L，或从开始菜单选择锁屏。"),
                RecoveryStep("回到手机重试", "点击下方「重新尝试」，等待电脑响应。"),
                RecoveryStep("确认进入桌面", "成功后手机会显示本次解锁回执。")
            ),
            code = code
        )
        raw.contains("no_credential") -> UiError(
            title = "尚未保存 Windows 凭据",
            message = "电脑还没有保存解锁所需的 Windows 密码，手机端无法代为提交。",
            steps = listOf(
                RecoveryStep("打开电脑托盘", "右键 BandKey 图标，选择「设置解锁凭据」。"),
                RecoveryStep("保存 Windows 密码", "密码只保存在电脑本机，不会发送到手机。"),
                RecoveryStep("重新发起解锁", "返回手机后点击「重新尝试」。")
            ),
            code = code
        )
        raw.contains("password_invalid") -> UiError(
            title = "Windows 凭据已失效",
            message = "电脑保存的密码可能已经更改，需要更新后才能继续使用手机解锁。",
            steps = listOf(
                RecoveryStep("更新解锁凭据", "在电脑托盘重新输入当前 Windows 账户密码。"),
                RecoveryStep("核对 Windows 账户", "确认使用的是当前登录账户，而不是旧账户。"),
                RecoveryStep("回到手机重试", "保存成功后点击「重新尝试」。")
            ),
            code = code
        )
        raw.contains("unlock_not_ready") -> UiError(
            title = "解锁组件未就绪",
            message = "Credential Provider 尚未加载，登录界面暂时无法接收手机解锁请求。",
            steps = listOf(
                RecoveryStep("重启电脑", "让 Credential Provider 随登录界面重新加载。"),
                RecoveryStep("修复 Windows 组件", "如仍失败，重新运行 BandKey Windows 安装程序。"),
                RecoveryStep("检查托盘服务", "确认 BandKey 托盘显示服务已启动。")
            ),
            code = code
        )
        else -> UiError(
            title = "解锁失败",
            message = raw.ifBlank { "电脑没有返回具体原因，请检查连接状态后重试。" },
            steps = listOf(
                RecoveryStep("检查电脑服务", "确认托盘显示 BandKey 服务已启动，蓝牙广播可用。"),
                RecoveryStep("检查连接通道", "手机与电脑保持在同一网络，或保持蓝牙开启。"),
                RecoveryStep("查看诊断日志", "如仍失败，检查电脑端 tray.log 与 cp.log。")
            ),
            code = code
        )
    }
}

private fun humanMessage(raw: String): String {
    val index = raw.indexOf(": ")
    return if (index >= 0) raw.substring(index + 2) else raw
}

internal fun pcStatusSummary(status: PcStatus): String = when {
    !status.checked -> "正在确认电脑状态…"
    status.protocolVersion < 2 -> "电脑服务版本过旧，请在电脑上重新安装 BandKey 1.8.0 或更高版本"
    !status.online -> "电脑离线，等待重新连接"
    status.revoked -> "设备已被电脑撤销，请重新配对"
    !status.paired -> "电脑未确认此设备，请重新配对"
    status.credentialRejected -> "Windows 密码已失效，请在电脑托盘更新"
    !status.credentialSet -> "电脑尚未保存 Windows 解锁凭据"
    !status.isLocked -> "电脑当前未锁屏，或解锁组件尚未连接；解锁请求只在锁屏界面生效"
    !status.unlockReady -> "解锁组件尚未就绪，请检查电脑端服务"
    else -> "电脑已就绪，等待手机解锁"
}

internal fun targetLabel(serverUrl: String, mode: String): String {
    val host = hostFromUrl(serverUrl)
    return if (host.isNullOrBlank() || mode == "ble") {
        "BandKey 电脑"
    } else {
        host
    }
}

internal fun forName(recordName: String, fallback: String): String =
    recordName.ifBlank { fallback }.ifBlank { "我的手机" }

internal fun shortDeviceId(deviceId: String): String {
    if (deviceId.length <= 18) {
        return deviceId
    }
    return "${deviceId.take(10)}…${deviceId.takeLast(6)}"
}

internal fun formatFullTime(epochMillis: Long): String =
    SimpleDateFormat("yyyy-MM-dd HH:mm", Locale.getDefault()).format(Date(epochMillis))

internal fun formatClockTime(epochMillis: Long): String =
    SimpleDateFormat("HH:mm", Locale.getDefault()).format(Date(epochMillis))

internal fun formatShortTime(epochMillis: Long): String =
    SimpleDateFormat("MM-dd HH:mm", Locale.getDefault()).format(Date(epochMillis))

internal fun formatReceiptTime(epochMillis: Long): String =
    SimpleDateFormat("yyyy-MM-dd HH:mm:ss", Locale.getDefault()).format(Date(epochMillis))

internal fun hostFromUrl(url: String): String? {
    val authority = url.substringAfter("://", url).substringBefore('/')
    if (authority.isBlank()) {
        return null
    }

    return if (authority.startsWith("[")) {
        authority.substringAfter('[').substringBefore(']')
    } else {
        authority.substringBeforeLast(':', authority)
    }.takeIf { it.isNotBlank() }
}
