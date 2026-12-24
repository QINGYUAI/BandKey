package com.bandkey.app

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp

@Composable
internal fun UnlockHome(
    mode: String,
    activeChannel: String?,
    paired: Boolean,
    pcStatus: PcStatus,
    credentialReady: Boolean,
    busy: Boolean,
    status: String,
    lastReceipt: UnlockReceipt?,
    nfcMode: Boolean,
    nfcAvailability: NfcAvailability,
    nfcKeys: List<NfcKeyRecord>,
    nfcPhase: NfcPhase,
    nfcNotice: String,
    nfcRejectedHint: String,
    nfcLastPurpose: NfcScanPurpose,
    onChannelChange: (String) -> Unit,
    onBindNfc: () -> Unit,
    onScanNfc: () -> Unit,
    onCancelNfc: () -> Unit,
    onOpenNfcSettings: () -> Unit,
    onRefreshNfc: () -> Unit,
    onUnlock: () -> Unit,
    onPair: () -> Unit,
    onOpenSettings: () -> Unit
) {
    if (nfcMode) {
        NfcUnlockHome(
            paired = paired,
            pcStatus = pcStatus,
            credentialReady = credentialReady,
            busy = busy,
            status = status,
            lastReceipt = lastReceipt,
            nfcAvailability = nfcAvailability,
            nfcKeys = nfcKeys,
            nfcPhase = nfcPhase,
            nfcNotice = nfcNotice,
            nfcRejectedHint = nfcRejectedHint,
            nfcLastPurpose = nfcLastPurpose,
            onChannelChange = onChannelChange,
            onBindNfc = onBindNfc,
            onScanNfc = onScanNfc,
            onCancelNfc = onCancelNfc,
            onOpenNfcSettings = onOpenNfcSettings,
            onRefreshNfc = onRefreshNfc,
            onPair = onPair
        )
        return
    }

    PhoneUnlockHome(
        mode = mode,
        activeChannel = activeChannel,
        paired = paired,
        pcStatus = pcStatus,
        credentialReady = credentialReady,
        busy = busy,
        status = status,
        lastReceipt = lastReceipt,
        nfcKeys = nfcKeys,
        onChannelChange = onChannelChange,
        onUnlock = onUnlock,
        onPair = onPair,
        onOpenSettings = onOpenSettings
    )
}

@Composable
internal fun PhoneUnlockHome(
    mode: String,
    activeChannel: String?,
    paired: Boolean,
    pcStatus: PcStatus,
    credentialReady: Boolean,
    busy: Boolean,
    status: String,
    lastReceipt: UnlockReceipt?,
    nfcKeys: List<NfcKeyRecord>,
    onChannelChange: (String) -> Unit,
    onUnlock: () -> Unit,
    onPair: () -> Unit,
    onOpenSettings: () -> Unit
) {
    val channelValue = when (activeChannel) {
        "ble" -> "蓝牙 LE"
        "lan" -> "局域网"
        else -> if (mode == "ble") "蓝牙优先" else "局域网优先"
    }
    val pcHeading = when {
        busy -> "正在连接电脑"
        !paired -> "先配对一台电脑"
        !pcStatus.checked -> "正在确认电脑状态"
        pcStatus.protocolVersion < 2 -> "电脑服务需要升级"
        !pcStatus.online -> "电脑离线"
        pcStatus.revoked -> "设备已被电脑撤销"
        !pcStatus.paired -> "电脑未确认此设备"
        pcStatus.credentialRejected -> "Windows 凭据已失效"
        !pcStatus.credentialSet -> "电脑缺少解锁凭据"
        !pcStatus.isLocked -> "电脑未锁屏或组件未就绪"
        else -> "电脑已就绪"
    }
    val linkValue = when {
        !paired -> "尚未配对"
        pcStatus.online -> "已连接"
        else -> "等待连接"
    }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .padding(horizontal = 20.dp)
    ) {
        Spacer(Modifier.height(12.dp))
        BrandHeader(
            statusText = when {
                !paired -> "待配对"
                busy || !pcStatus.checked -> "连接中"
                pcStatus.online -> "电脑在线"
                else -> "电脑离线"
            },
            tone = when {
                !paired -> Bk.Iris
                busy || !pcStatus.checked -> Bk.Amber
                pcStatus.online -> Bk.Good
                else -> Bk.Coral
            },
            pulsing = busy
        )

        Column(
            modifier = Modifier
                .weight(1f)
                .verticalScroll(rememberScrollState())
        ) {
            Spacer(Modifier.height(16.dp))
            Text(
                text = if (paired) "安全连接已建立" else "尚未建立安全连接",
                color = Bk.Muted,
                fontSize = 11.sp,
                modifier = Modifier.revealIn(0)
            )
            Spacer(Modifier.height(6.dp))
            Text(
                text = pcHeading,
                color = Bk.Text,
                fontSize = 27.sp,
                lineHeight = 32.sp,
                fontWeight = FontWeight.Bold,
                modifier = Modifier.revealIn(1)
            )
            Spacer(Modifier.height(6.dp))
            Text(
                text = if (paired) "锁定电脑后，点按即可解锁" else "先在电脑托盘开启配对",
                color = Bk.Muted,
                fontSize = 11.sp,
                lineHeight = 16.sp,
                modifier = Modifier.revealIn(2)
            )

            Spacer(Modifier.height(16.dp))
            TechCard(
                modifier = Modifier
                    .fillMaxWidth()
                    .revealIn(3)
                    .clip(RoundedCornerShape(18.dp))
                    .clickable { onOpenSettings() },
                padding = 13.dp
            ) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    GlyphBadge(
                        glyph = BkGlyph.DESKTOP,
                        tone = Bk.Mint,
                        size = 38.dp
                    )
                    Spacer(Modifier.width(11.dp))
                    Column(modifier = Modifier.weight(1f)) {
                        Text(
                            text = "我的电脑",
                            color = Bk.Text,
                            fontSize = 13.sp,
                            fontWeight = FontWeight.Bold
                        )
                        Spacer(Modifier.height(3.dp))
                        Text(
                            text = "$channelValue · $linkValue",
                            color = Bk.Muted,
                            fontSize = 10.sp
                        )
                    }
                    BkIcon(
                        glyph = BkGlyph.CHEVRON_RIGHT,
                        tint = Bk.Dim,
                        modifier = Modifier.size(16.dp)
                    )
                }
            }

            Spacer(Modifier.height(12.dp))
            StatusRail(
                modifier = Modifier.revealIn(4),
                items = listOf(
                    RailItem(
                        label = "连接通道",
                        value = channelValue,
                        tone = if (pcStatus.online) Bk.Good else Bk.Amber,
                        pulsing = busy,
                        glyph = if (mode == "ble") BkGlyph.BLUETOOTH else BkGlyph.LINK
                    ),
                    RailItem(
                        label = "设备身份",
                        value = when {
                            pcStatus.revoked -> "已撤销"
                            paired -> "已配对"
                            else -> "未配对"
                        },
                        tone = when {
                            pcStatus.revoked -> Bk.Coral
                            paired -> Bk.Good
                            else -> Bk.Iris
                        },
                        glyph = BkGlyph.SHIELD
                    ),
                    RailItem(
                        label = "Windows 凭据",
                        value = when {
                            credentialReady -> "已保存"
                            pcStatus.credentialRejected -> "已失效"
                            else -> "待确认"
                        },
                        tone = when {
                            credentialReady -> Bk.Good
                            pcStatus.credentialRejected -> Bk.Coral
                            else -> Bk.Amber
                        },
                        glyph = BkGlyph.KEY
                    )
                )
            )

            Spacer(Modifier.height(12.dp))
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .revealIn(5)
                    .clip(RoundedCornerShape(16.dp))
                    .background(Bk.AccentSoft)
                    .clickable { onChannelChange("nfc") }
                    .techSpotlight(
                        shape = RoundedCornerShape(16.dp),
                        color = Bk.Mint,
                        intensity = Bk.spotlightAlpha
                    )
                    .padding(12.dp),
                verticalAlignment = Alignment.CenterVertically
            ) {
                Box(
                    modifier = Modifier
                        .size(36.dp)
                        .clip(RoundedCornerShape(12.dp))
                        .background(Bk.Surface),
                    contentAlignment = Alignment.Center
                ) {
                    BkIcon(
                        glyph = BkGlyph.NFC,
                        tint = Bk.Mint,
                        modifier = Modifier.size(18.dp)
                    )
                }
                Spacer(Modifier.width(11.dp))
                Column(modifier = Modifier.weight(1f)) {
                    Text(
                        text = "NFC 钥匙",
                        color = Bk.Text,
                        fontSize = 11.sp,
                        fontWeight = FontWeight.Bold
                    )
                    Spacer(Modifier.height(3.dp))
                    Text(
                        text = if (nfcKeys.isEmpty()) {
                            "绑定实体卡作为备用钥匙"
                        } else {
                            "贴卡即可发起安全验证"
                        },
                        color = Bk.Muted,
                        fontSize = 10.sp
                    )
                }
                Text(
                    text = if (nfcKeys.isEmpty()) "去绑定" else "已开启",
                    color = Bk.Good,
                    fontSize = 10.sp,
                    fontWeight = FontWeight.Bold
                )
            }

            if (lastReceipt != null) {
                Spacer(Modifier.height(12.dp))
                Text(
                    text = "上次解锁 ${formatClockTime(lastReceipt.at)} · ${lastReceipt.channel}",
                    color = Bk.Dim,
                    fontSize = 10.sp
                )
            }
            Spacer(Modifier.height(16.dp))
        }

        PrimaryAction(
            text = when {
                paired && busy -> "正在解锁…"
                paired -> "立即解锁"
                else -> "配对电脑"
            },
            secondaryText = if (paired) {
                "本机密钥签名 · 电脑本地验证"
            } else {
                "安全绑定本机密钥"
            },
            enabled = !busy && (
                !paired || (
                    (pcStatus.checked && pcStatus.protocolVersion < 2) ||
                        (
                            pcStatus.online &&
                                pcStatus.paired &&
                                pcStatus.credentialSet &&
                                !pcStatus.credentialRejected
                            )
                    )
                ),
            busy = busy,
            glyph = if (paired) BkGlyph.LOCK else BkGlyph.KEY,
            onClick = if (paired) onUnlock else onPair,
            modifier = Modifier.fillMaxWidth()
        )
        Spacer(Modifier.height(8.dp))
        Text(
            text = status,
            color = if (status.contains("失败") || status.contains("错误")) {
                Bk.Coral
            } else {
                Bk.Dim
            },
            fontSize = 9.sp,
            maxLines = 1,
            overflow = TextOverflow.Ellipsis,
            modifier = Modifier.fillMaxWidth()
        )
        Spacer(Modifier.height(10.dp))
    }
}

@Composable
internal fun NfcUnlockHome(
    paired: Boolean,
    pcStatus: PcStatus,
    credentialReady: Boolean,
    busy: Boolean,
    status: String,
    lastReceipt: UnlockReceipt?,
    nfcAvailability: NfcAvailability,
    nfcKeys: List<NfcKeyRecord>,
    nfcPhase: NfcPhase,
    nfcNotice: String,
    nfcRejectedHint: String,
    nfcLastPurpose: NfcScanPurpose,
    onChannelChange: (String) -> Unit,
    onBindNfc: () -> Unit,
    onScanNfc: () -> Unit,
    onCancelNfc: () -> Unit,
    onOpenNfcSettings: () -> Unit,
    onRefreshNfc: () -> Unit,
    onPair: () -> Unit
) {
    val activeKey = nfcKeys.firstOrNull()
    val unavailable = nfcAvailability != NfcAvailability.READY
    val scanning = nfcPhase == NfcPhase.SCANNING
    val writing = nfcPhase == NfcPhase.BINDING
    val confirming = nfcPhase == NfcPhase.CONFIRM
    val verifying = nfcPhase == NfcPhase.VERIFYING
    val rejected = nfcPhase == NfcPhase.REJECTED
    val failed = nfcPhase == NfcPhase.ERROR

    val heading = when {
        nfcAvailability == NfcAvailability.UNSUPPORTED -> "这台手机不支持 NFC"
        nfcAvailability == NfcAvailability.DISABLED -> "请开启 NFC"
        scanning && activeKey == null -> "绑定 NFC 钥匙"
        scanning -> "贴卡解锁"
        writing -> "正在写入卡片"
        confirming -> "确认覆盖卡片"
        verifying -> "正在验证卡片"
        rejected -> "这张卡尚未绑定"
        failed -> "NFC 读取失败"
        activeKey == null -> "还没有 NFC 钥匙"
        !paired -> "先配对一台电脑"
        !pcStatus.checked -> "正在确认电脑状态"
        pcStatus.protocolVersion < 2 -> "电脑服务需要升级"
        !pcStatus.online -> "电脑离线"
        pcStatus.revoked -> "设备授权已撤销"
        !credentialReady -> "请检查 Windows 凭据"
        else -> "贴卡解锁"
    }
    val subtitle = when {
        nfcAvailability == NfcAvailability.UNSUPPORTED ->
            "NFC 解锁需要读卡硬件，仍可使用蓝牙或局域网。"
        nfcAvailability == NfcAvailability.DISABLED ->
            "请先在系统设置中开启 NFC。"
        scanning && activeKey == null ->
            "将卡片贴近手机背面；已有数据会先询问是否覆盖。"
        scanning ->
            "将 NFC 钥匙贴近手机背面。"
        writing ->
            "保持卡片贴近手机，写入完成后自动保存。"
        confirming ->
            nfcNotice.ifBlank { "卡片已有其他数据，确认后覆盖。" }
        verifying ->
            "正在本机核对钥匙身份。"
        rejected ->
            nfcRejectedHint.ifBlank {
                "卡片内容不属于本机"
            }.let { "$it · 未加入授权列表" }
        failed ->
            nfcNotice.ifBlank { "请重新贴卡，或确认卡片支持 NDEF。" }
        activeKey == null ->
            "绑定一张实体卡，作为本机备用钥匙。"
        !paired ->
            "钥匙已绑定，解锁前仍需完成一次设备配对。"
        else ->
            "贴卡即可发起解锁，卡片内容不会离开手机。"
    }
    val dialState = when {
        unavailable -> NfcDialState.UNAVAILABLE
        scanning -> NfcDialState.SCANNING
        confirming -> NfcDialState.SCANNING
        writing || verifying || busy -> NfcDialState.VERIFYING
        rejected -> NfcDialState.REJECTED
        activeKey == null -> NfcDialState.UNBOUND
        else -> NfcDialState.READY
    }
    val dialLabel = when (dialState) {
        NfcDialState.UNBOUND -> "未绑定"
        NfcDialState.READY -> "等待贴卡"
        NfcDialState.SCANNING -> if (confirming) "确认覆盖" else "等待贴卡"
        NfcDialState.VERIFYING -> if (writing) "正在写入" else "验证中"
        NfcDialState.REJECTED -> "验证失败"
        NfcDialState.UNAVAILABLE -> "NFC 不可用"
    }
    val tone = when {
        nfcAvailability == NfcAvailability.UNSUPPORTED -> Bk.Coral
        rejected || failed -> Bk.Coral
        nfcAvailability == NfcAvailability.DISABLED -> Bk.Amber
        scanning || writing || confirming || verifying || busy -> Bk.Amber
        !paired -> Bk.Iris
        !pcStatus.checked -> Bk.Amber
        activeKey == null -> Bk.Dim
        pcStatus.online -> Bk.Good
        else -> Bk.Coral
    }
    val headerStatus = when {
        nfcAvailability == NfcAvailability.UNSUPPORTED -> "NFC 不可用"
        nfcAvailability == NfcAvailability.DISABLED -> "NFC 已关闭"
        rejected -> "验证失败"
        failed -> "读取失败"
        scanning -> "扫描中"
        confirming -> "等待确认"
        writing || verifying || busy -> "验证中"
        !paired -> "待配对"
        activeKey == null -> "未绑定"
        !pcStatus.checked -> "连接中"
        pcStatus.online -> "电脑在线"
        else -> "电脑离线"
    }
    val primaryText = when {
        nfcAvailability == NfcAvailability.UNSUPPORTED -> "NFC 不可用"
        nfcAvailability == NfcAvailability.DISABLED -> "前往系统设置"
        scanning -> "正在扫描…"
        writing -> "正在写入卡片…"
        confirming -> "等待确认覆盖…"
        verifying || busy -> "正在验证卡片…"
        rejected || failed ->
            if (nfcLastPurpose == NfcScanPurpose.BIND || activeKey == null) "重新绑定 NFC 钥匙" else "重新贴卡"
        activeKey == null -> "绑定 NFC 钥匙"
        !paired -> "先配对电脑"
        else -> "开始贴卡解锁"
    }
    val primaryBusy = scanning || writing || confirming || verifying || busy
    val primaryEnabled = when {
        nfcAvailability == NfcAvailability.UNSUPPORTED -> false
        primaryBusy -> false
        nfcAvailability == NfcAvailability.DISABLED -> true
        else -> true
    }
    val primaryAction = when {
        nfcAvailability == NfcAvailability.DISABLED -> onOpenNfcSettings
        rejected || failed ->
            if (nfcLastPurpose == NfcScanPurpose.BIND || activeKey == null) onBindNfc else onScanNfc
        scanning || writing || confirming || verifying || busy -> ({})
        activeKey == null -> onBindNfc
        !paired -> onPair
        else -> onScanNfc
    }

    BoxWithConstraints(modifier = Modifier.fillMaxSize()) {
        val dialSize = minOf(maxWidth * 0.58f, 200.dp)
        Column(
            modifier = Modifier
                .fillMaxSize()
                .padding(horizontal = 20.dp)
        ) {
            Spacer(Modifier.height(12.dp))
            BrandHeader(
                statusText = headerStatus,
                tone = tone,
                pulsing = scanning || writing || confirming || verifying || busy
            )

            Column(
                modifier = Modifier
                    .weight(1f)
                    .verticalScroll(rememberScrollState())
            ) {
                Spacer(Modifier.height(16.dp))
                Text(
                    text = heading,
                    color = Bk.Text,
                    fontSize = 27.sp,
                    lineHeight = 32.sp,
                    fontWeight = FontWeight.Bold,
                    modifier = Modifier.revealIn(0)
                )
                Spacer(Modifier.height(6.dp))
                Text(
                    text = subtitle,
                    color = Bk.Muted,
                    fontSize = 11.sp,
                    lineHeight = 17.sp,
                    modifier = Modifier.revealIn(1)
                )

                Spacer(Modifier.height(10.dp))
                Box(
                    modifier = Modifier
                        .fillMaxWidth()
                        .revealIn(2),
                    contentAlignment = Alignment.Center
                ) {
                    NfcTapDial(
                        state = dialState,
                        statusLabel = dialLabel,
                        modifier = Modifier.size(dialSize)
                    )
                }
                Spacer(Modifier.height(10.dp))

                StatusRail(
                    modifier = Modifier.revealIn(3),
                    items = listOf(
                        RailItem(
                            label = "NFC 读取器",
                            value = when (nfcAvailability) {
                                NfcAvailability.READY ->
                                    if (scanning) "正在扫描" else "已启用"
                                NfcAvailability.DISABLED -> "已关闭"
                                NfcAvailability.UNSUPPORTED -> "不可用"
                            },
                            tone = when (nfcAvailability) {
                                NfcAvailability.READY ->
                                    if (scanning) Bk.Amber else Bk.Good
                                NfcAvailability.DISABLED -> Bk.Amber
                                NfcAvailability.UNSUPPORTED -> Bk.Coral
                            },
                            pulsing = scanning,
                            glyph = BkGlyph.NFC
                        ),
                        RailItem(
                            label = "NFC 钥匙",
                            value = activeKey?.hint ?: "未绑定",
                            meta = activeKey?.name ?: "",
                            tone = when {
                                rejected || failed -> Bk.Coral
                                activeKey != null -> Bk.Iris
                                else -> Bk.Dim
                            },
                            glyph = BkGlyph.KEY
                        ),
                        RailItem(
                            label = "Windows 凭据",
                            value = if (credentialReady) "已保存" else "待确认",
                            tone = if (credentialReady) Bk.Good else Bk.Amber,
                            pulsing = !credentialReady,
                            glyph = BkGlyph.KEY
                        )
                    )
                )

                if (lastReceipt != null) {
                    Spacer(Modifier.height(12.dp))
                    Text(
                        text = "上次解锁 ${formatClockTime(lastReceipt.at)} · ${lastReceipt.channel}",
                        color = Bk.Dim,
                        fontSize = 10.sp
                    )
                }
                Spacer(Modifier.height(12.dp))
                if (nfcNotice.isNotBlank()) {
                    StatusNote(
                        text = nfcNotice,
                        tone = when {
                            rejected || failed -> Bk.Coral
                            scanning || writing || verifying || busy -> Bk.Amber
                            activeKey != null -> Bk.Good
                            else -> Bk.Muted
                        },
                        glyph = when {
                            rejected || failed -> BkGlyph.ALERT
                            activeKey != null -> BkGlyph.SHIELD
                            else -> BkGlyph.NFC
                        }
                    )
                }
                Spacer(Modifier.height(16.dp))
            }

            PrimaryAction(
                text = primaryText,
                secondaryText = when {
                    nfcAvailability == NfcAvailability.UNSUPPORTED -> "当前设备没有 NFC 读卡硬件"
                    nfcAvailability == NfcAvailability.DISABLED -> "开启 NFC 后返回重试"
                    scanning -> "把卡片贴近手机背面"
                    writing -> "请保持卡片贴近手机"
                    verifying || busy -> "正在核对钥匙身份"
                    rejected || failed -> "重新读取并验证卡片"
                    activeKey == null -> "卡片只保存随机身份令牌"
                    !paired -> "安全绑定本机密钥"
                    else -> activeKey.hint
                },
                enabled = primaryEnabled,
                busy = primaryBusy,
                glyph = if (activeKey == null) BkGlyph.NFC else BkGlyph.LOCK,
                tone = if (rejected || failed) Bk.Coral else Bk.Mint,
                onClick = primaryAction,
                modifier = Modifier.fillMaxWidth()
            )
            Spacer(Modifier.height(8.dp))
            SecondaryAction(
                text = when {
                    nfcAvailability == NfcAvailability.DISABLED -> "重新检测 NFC"
                    nfcAvailability == NfcAvailability.UNSUPPORTED -> "返回蓝牙解锁"
                    scanning -> "取消扫描"
                    rejected -> "继续使用蓝牙"
                    activeKey == null -> "继续使用蓝牙"
                    else -> "继续使用蓝牙"
                },
                onClick = when {
                    nfcAvailability == NfcAvailability.DISABLED -> onRefreshNfc
                    nfcAvailability == NfcAvailability.UNSUPPORTED -> ({ onChannelChange("phone") })
                    scanning -> onCancelNfc
                    rejected -> ({ onChannelChange("phone") })
                    else -> ({ onChannelChange("phone") })
                },
                enabled = !primaryBusy || scanning,
                tone = if (scanning) Bk.Amber else Bk.Muted,
                glyph = when {
                    nfcAvailability == NfcAvailability.DISABLED -> BkGlyph.REFRESH
                    scanning -> BkGlyph.CLOSE
                    rejected -> BkGlyph.BLUETOOTH
                    else -> BkGlyph.BLUETOOTH
                },
                modifier = Modifier.fillMaxWidth()
            )
            Spacer(Modifier.height(8.dp))
            StatusNote(
                text = status,
                tone = if (status.contains("失败") || status.contains("错误")) Bk.Coral else Bk.Dim
            )
            Spacer(Modifier.height(10.dp))
        }
    }
}
