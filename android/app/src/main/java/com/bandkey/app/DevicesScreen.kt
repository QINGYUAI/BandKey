package com.bandkey.app

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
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
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp

@Composable
internal fun DevicesScreen(
    deviceName: String,
    deviceId: String,
    pairedAt: Long,
    busy: Boolean,
    nfcAvailability: NfcAvailability,
    nfcKeys: List<NfcKeyRecord>,
    onPair: () -> Unit,
    onRequestUnpair: () -> Unit,
    onBindNfc: () -> Unit,
    onRenameNfc: (NfcKeyRecord) -> Unit,
    onDeleteNfc: (NfcKeyRecord) -> Unit
) {
    val paired = deviceId.isNotEmpty()
    Column(
        modifier = Modifier
            .fillMaxSize()
            .padding(horizontal = 20.dp)
    ) {
        Spacer(Modifier.height(12.dp))
        BrandHeader(
            statusText = if (paired) "已配对" else "待配对",
            tone = if (paired) Bk.Good else Bk.Iris,
            pulsing = false
        )

        Row(
            modifier = Modifier
                .fillMaxWidth()
                .padding(top = 16.dp),
            verticalAlignment = Alignment.CenterVertically
        ) {
            Text(
                text = "授权设备",
                color = Bk.Text,
                fontSize = 25.sp,
                fontWeight = FontWeight.Bold,
                modifier = Modifier.weight(1f)
            )
            IconAction(
                glyph = BkGlyph.PLUS,
                onClick = onPair,
                tint = Bk.Mint,
                enabled = !busy
            )
        }

        Column(
            modifier = Modifier
                .weight(1f)
                .verticalScroll(rememberScrollState())
                .padding(top = 16.dp)
        ) {
            TechCard(
                modifier = Modifier
                    .fillMaxWidth()
                    .revealIn(0),
                padding = 14.dp
            ) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Column(modifier = Modifier.weight(1f)) {
                        Text(
                            text = "可解锁设备",
                            color = Bk.Muted,
                            fontSize = 10.sp
                        )
                        Spacer(Modifier.height(4.dp))
                        Text(
                            text = if (paired) "1 台" else "0 台",
                            color = if (paired) Bk.Good else Bk.Dim,
                            fontSize = 17.sp,
                            fontWeight = FontWeight.Bold
                        )
                    }
                    Column(horizontalAlignment = Alignment.End) {
                        Text(
                            text = "上次配对",
                            color = Bk.Muted,
                            fontSize = 10.sp
                        )
                        Spacer(Modifier.height(4.dp))
                        Text(
                            text = if (pairedAt > 0) formatShortTime(pairedAt) else "尚未配对",
                            color = Bk.Text,
                            fontSize = 11.sp,
                            fontFamily = if (pairedAt > 0) {
                                FontFamily.Monospace
                            } else {
                                FontFamily.Default
                            }
                        )
                    }
                }
            }

            Spacer(Modifier.height(14.dp))
            SectionLabel(
                text = "NFC 钥匙",
                trailing = "${nfcKeys.size}/${NfcKeyStore.MAX_KEYS}"
            )
            Spacer(Modifier.height(8.dp))
            if (nfcKeys.isEmpty()) {
                TechCard(
                    modifier = Modifier
                        .fillMaxWidth()
                        .revealIn(1),
                    padding = 16.dp
                ) {
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        GlyphBadge(
                            glyph = BkGlyph.NFC,
                            tone = Bk.Iris,
                            size = 42.dp
                        )
                        Spacer(Modifier.width(12.dp))
                        Column(modifier = Modifier.weight(1f)) {
                            Text(
                                text = "还没有 NFC 钥匙",
                                color = Bk.Text,
                                fontSize = 13.sp,
                                fontWeight = FontWeight.Bold
                            )
                            Spacer(Modifier.height(3.dp))
                            Text(
                                text = "为本机写入一张实体卡作为备用钥匙。",
                                color = Bk.Muted,
                                fontSize = 9.sp,
                                lineHeight = 14.sp
                            )
                        }
                    }
                    Spacer(Modifier.height(12.dp))
                    SecondaryAction(
                        text = "绑定 NFC 钥匙",
                        onClick = onBindNfc,
                        enabled = !busy && nfcAvailability != NfcAvailability.UNSUPPORTED,
                        tone = Bk.Iris,
                        glyph = BkGlyph.NFC,
                        modifier = Modifier.fillMaxWidth()
                    )
                }
            } else {
                nfcKeys.forEachIndexed { index, record ->
                    if (index > 0) {
                        Spacer(Modifier.height(8.dp))
                    }
                    NfcKeyRow(
                        record = record,
                        onRename = { onRenameNfc(record) },
                        onDelete = { onDeleteNfc(record) }
                    )
                }
                Spacer(Modifier.height(8.dp))
                SecondaryAction(
                    text = if (nfcKeys.size >= NfcKeyStore.MAX_KEYS) {
                        "已达 ${NfcKeyStore.MAX_KEYS} 张上限"
                    } else {
                        "添加另一张 NFC 钥匙"
                    },
                    onClick = onBindNfc,
                    enabled = !busy &&
                        nfcKeys.size < NfcKeyStore.MAX_KEYS &&
                        nfcAvailability != NfcAvailability.UNSUPPORTED,
                    tone = Bk.Iris,
                    glyph = BkGlyph.PLUS,
                    modifier = Modifier.fillMaxWidth()
                )
            }
            Spacer(Modifier.height(8.dp))
            StatusNote(
                text = when (nfcAvailability) {
                    NfcAvailability.READY -> "NFC 由手机本地读取，电脑只接收签名请求。"
                    NfcAvailability.DISABLED -> "系统 NFC 已关闭，绑定前需要先开启。"
                    NfcAvailability.UNSUPPORTED -> "当前手机没有 NFC 读卡硬件。"
                },
                tone = when (nfcAvailability) {
                    NfcAvailability.READY -> Bk.Dim
                    NfcAvailability.DISABLED -> Bk.Amber
                    NfcAvailability.UNSUPPORTED -> Bk.Coral
                },
                glyph = when (nfcAvailability) {
                    NfcAvailability.READY -> BkGlyph.SHIELD
                    else -> BkGlyph.ALERT
                }
            )

            Spacer(Modifier.height(18.dp))
            SectionLabel(text = "设备详情")
            Spacer(Modifier.height(10.dp))
            if (paired) {
                DeviceRow(
                    name = deviceName.ifBlank { "我的手机" },
                    meta = "Android · ECDSA P-256 · 本机签名",
                    trailing = "当前设备",
                    active = true
                )
                Spacer(Modifier.height(14.dp))
                SettingCard(
                    title = "设备凭据",
                    subtitle = "配对记录由 Android Keystore 加密保存",
                    statusText = "已验证",
                    statusTone = Bk.Good
                ) {
                    InfoRow(
                        label = "配对时间",
                        value = formatFullTime(pairedAt),
                        mono = true
                    )
                    InfoRow(
                        label = "设备 ID",
                        value = shortDeviceId(deviceId),
                        mono = true,
                        valueColor = Bk.Mint,
                        valueSize = 10
                    )
                    InfoRow(
                        label = "签名算法",
                        value = "ECDSA P-256"
                    )
                    InfoRow(
                        label = "私钥位置",
                        value = "Android Keystore",
                        valueColor = Bk.Iris
                    )
                }
                Spacer(Modifier.height(18.dp))
                SectionLabel(text = "访问策略")
                Spacer(Modifier.height(8.dp))
                StatusNote(
                    text = "删除设备后，其私钥立即失效，无法再解锁这台电脑。",
                    tone = Bk.Muted,
                    glyph = BkGlyph.SHIELD
                )
                Spacer(Modifier.height(14.dp))
                SecondaryAction(
                    text = "解除本机配对",
                    onClick = onRequestUnpair,
                    tone = Bk.Coral,
                    glyph = BkGlyph.TRASH,
                    enabled = !busy,
                    modifier = Modifier.fillMaxWidth()
                )
            } else {
                TechCard(modifier = Modifier.fillMaxWidth(), padding = 20.dp) {
                    Box(
                        modifier = Modifier
                            .size(54.dp)
                            .clip(CircleShape)
                            .background(Bk.Iris.copy(alpha = 0.09f)),
                        contentAlignment = Alignment.Center
                    ) {
                        BkIcon(
                            glyph = BkGlyph.PHONE,
                            tint = Bk.Iris,
                            modifier = Modifier.size(24.dp)
                        )
                    }
                    Spacer(Modifier.height(15.dp))
                    Text(
                        text = "尚未绑定设备",
                        color = Bk.Text,
                        fontSize = 18.sp,
                        fontWeight = FontWeight.Bold
                    )
                    Spacer(Modifier.height(5.dp))
                    Text(
                        text = "完成一次配对后，这台手机即可解锁电脑。",
                        color = Bk.Muted,
                        fontSize = 10.sp,
                        lineHeight = 15.sp
                    )
                    Spacer(Modifier.height(18.dp))
                    PrimaryAction(
                        text = "开始配对",
                        enabled = !busy,
                        glyph = BkGlyph.KEY,
                        onClick = onPair,
                        modifier = Modifier.fillMaxWidth()
                    )
                }
            }
            Spacer(Modifier.height(24.dp))
        }
    }
}

@Composable
private fun NfcKeyRow(
    record: NfcKeyRecord,
    onRename: () -> Unit,
    onDelete: () -> Unit
) {
    TechCard(modifier = Modifier.fillMaxWidth(), padding = 14.dp) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            GlyphBadge(
                glyph = BkGlyph.NFC,
                tone = Bk.Iris,
                size = 40.dp
            )
            Spacer(Modifier.width(11.dp))
            Column(modifier = Modifier.weight(1f)) {
                Text(
                    text = record.name,
                    color = Bk.Text,
                    fontSize = 13.sp,
                    fontWeight = FontWeight.Bold,
                    maxLines = 1
                )
                Spacer(Modifier.height(3.dp))
                Text(
                    text = record.hint,
                    color = Bk.Mint,
                    fontSize = 10.sp,
                    fontFamily = FontFamily.Monospace,
                    letterSpacing = 0.5.sp
                )
            }
            IconAction(
                glyph = BkGlyph.KEY,
                onClick = onRename,
                tint = Bk.Muted
            )
            Spacer(Modifier.width(6.dp))
            IconAction(
                glyph = BkGlyph.TRASH,
                onClick = onDelete,
                tint = Bk.Coral
            )
        }
        Spacer(Modifier.height(10.dp))
        Row(verticalAlignment = Alignment.CenterVertically) {
            Text(
                text = if (record.lastUsedAt > 0) {
                    "最近使用 ${formatShortTime(record.lastUsedAt)}"
                } else {
                    "尚未使用"
                },
                color = Bk.Muted,
                fontSize = 9.sp,
                modifier = Modifier.weight(1f)
            )
            Text(
                text = "仅保存在本机",
                color = Bk.Dim,
                fontSize = 9.sp
            )
        }
    }
}
