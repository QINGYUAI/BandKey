package com.bandkey.app

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Text
import androidx.compose.material3.Switch
import androidx.compose.material3.SwitchDefaults
import androidx.compose.runtime.Composable
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp

@Composable
internal fun PairingOverlay(
    deviceName: String,
    mode: String,
    activeChannel: String?,
    pairingId: String?,
    serverFingerprint: String?,
    fingerprintConfirmed: Boolean,
    pinInput: String,
    pairError: String?,
    remainingSeconds: Int,
    busy: Boolean,
    status: String,
    onFingerprintConfirmedChange: (Boolean) -> Unit,
    onPinChange: (String) -> Unit,
    onConfirm: () -> Unit,
    onResend: () -> Unit,
    onClose: () -> Unit
) {
    val canClose = pairingId == null || !busy
    Box(modifier = Modifier.fillMaxSize()) {
        Box(
            modifier = Modifier
                .fillMaxSize()
                .background(Color.Black.copy(alpha = 0.74f))
                .clickable(
                    interactionSource = remember { MutableInteractionSource() },
                    indication = null,
                    enabled = canClose,
                    onClick = onClose
                )
        )

        Column(
            modifier = Modifier
                .align(Alignment.BottomCenter)
                .fillMaxWidth()
                .heightIn(max = 640.dp)
                .imePadding()
                .navigationBarsPadding()
                .clip(RoundedCornerShape(topStart = 28.dp, topEnd = 28.dp))
                .background(Bk.Surface2)
                .border(
                    1.dp,
                    Bk.Line,
                    RoundedCornerShape(topStart = 28.dp, topEnd = 28.dp)
                )
        ) {
            Box(
                modifier = Modifier
                    .padding(top = 10.dp)
                    .align(Alignment.CenterHorizontally)
                    .width(38.dp)
                    .height(4.dp)
                    .clip(RoundedCornerShape(2.dp))
                    .background(Bk.LineStrong)
            )

            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(horizontal = 20.dp, vertical = 10.dp),
                verticalAlignment = Alignment.CenterVertically
            ) {
                IconAction(
                    glyph = BkGlyph.BACK,
                    onClick = onClose,
                    enabled = canClose,
                    tint = Bk.Muted
                )
                Spacer(Modifier.weight(1f))
                StatusPill(
                    text = when {
                        busy && pairingId == null -> "请求中"
                        pairingId != null -> "PIN 已就绪"
                        else -> "等待中"
                    },
                    tone = if (pairingId != null) Bk.Good else Bk.Amber,
                    pulsing = busy
                )
            }

            Column(
                modifier = Modifier
                    .weight(1f)
                    .verticalScroll(rememberScrollState())
                    .padding(horizontal = 20.dp)
            ) {
                Spacer(Modifier.height(8.dp))
                Text(
                    text = "配对这台电脑",
                    color = Bk.Text,
                    fontSize = 25.sp,
                    lineHeight = 30.sp,
                    fontWeight = FontWeight.Bold
                )
                Spacer(Modifier.height(5.dp))
                Text(
                    text = "在电脑托盘点按配对，输入其中的 6 位 PIN。",
                    color = Bk.Muted,
                    fontSize = 11.sp,
                    lineHeight = 17.sp
                )
                Spacer(Modifier.height(16.dp))

                TechCard(modifier = Modifier.fillMaxWidth(), padding = 13.dp) {
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        GlyphBadge(
                            glyph = BkGlyph.PHONE,
                            tone = Bk.Iris,
                            size = 44.dp
                        )
                        Spacer(Modifier.width(12.dp))
                        Column(modifier = Modifier.weight(1f)) {
                            Text(
                                text = deviceName.ifBlank { "我的手机" },
                                color = Bk.Text,
                                fontSize = 13.sp,
                                fontWeight = FontWeight.Bold,
                                maxLines = 1
                            )
                            Spacer(Modifier.height(3.dp))
                            Text(
                                text = "Android · ECDSA P-256 · ${
                                    if ((activeChannel ?: mode) == "ble") "BLE" else "LAN"
                                }",
                                color = Bk.Dim,
                                fontSize = 9.sp
                            )
                        }
                        StatusPill(
                            text = if (pairingId != null) "已发送" else "建立中",
                            tone = if (pairingId != null) Bk.Good else Bk.Amber,
                            pulsing = busy
                        )
                    }
                }

                Spacer(Modifier.height(13.dp))
                StatusNote(
                    text = pairError ?: when {
                        pairingId != null -> "请在电脑托盘核对身份指纹和本次 PIN。"
                        busy -> "正在建立加密通道，请稍候…"
                        else -> status
                    },
                    tone = when {
                        pairError != null -> Bk.Coral
                        pairingId != null -> Bk.Good
                        else -> Bk.Amber
                    },
                    glyph = when {
                        pairError != null -> BkGlyph.ALERT
                        pairingId != null -> BkGlyph.CHECK
                        else -> BkGlyph.BLUETOOTH
                    }
                )

                if (!serverFingerprint.isNullOrBlank()) {
                    Spacer(Modifier.height(14.dp))
                    TechCard(modifier = Modifier.fillMaxWidth(), padding = 13.dp) {
                        Column {
                            Text(
                                text = "电脑身份指纹",
                                color = Bk.Muted,
                                fontSize = 10.sp,
                                fontWeight = FontWeight.SemiBold
                            )
                            Spacer(Modifier.height(6.dp))
                            Text(
                                text = serverFingerprint,
                                color = Bk.Mint,
                                fontSize = 17.sp,
                                lineHeight = 23.sp,
                                fontFamily = FontFamily.Monospace,
                                fontWeight = FontWeight.Bold,
                                letterSpacing = 0.8.sp
                            )
                            Spacer(Modifier.height(8.dp))
                            Row(
                                modifier = Modifier.fillMaxWidth(),
                                verticalAlignment = Alignment.CenterVertically
                            ) {
                                Text(
                                    text = "我已核对电脑托盘与本机指纹完全一致",
                                    color = Bk.Text,
                                    fontSize = 11.sp,
                                    lineHeight = 16.sp,
                                    modifier = Modifier.weight(1f)
                                )
                                Spacer(Modifier.width(10.dp))
                                Switch(
                                    checked = fingerprintConfirmed,
                                    onCheckedChange = onFingerprintConfirmedChange,
                                    enabled = pairingId != null && !busy,
                                    colors = SwitchDefaults.colors(
                                        checkedThumbColor = Bk.AccentInk,
                                        checkedTrackColor = Bk.Mint,
                                        uncheckedThumbColor = Bk.Muted,
                                        uncheckedTrackColor = Bk.Surface2,
                                        uncheckedBorderColor = Bk.LineStrong
                                    )
                                )
                            }
                        }
                    }
                }

                Spacer(Modifier.height(18.dp))
                SectionLabel(text = "配对 PIN", trailing = "6 位数字")
                Spacer(Modifier.height(9.dp))
                OtpInput(
                    value = pinInput,
                    onValueChange = onPinChange,
                    enabled = pairingId != null && !busy,
                    error = pairError?.contains("PIN") == true
                )
                Spacer(Modifier.height(14.dp))
                CountdownBar(
                    totalSeconds = 300,
                    remainingSeconds = remainingSeconds
                )

                Spacer(Modifier.height(18.dp))
                TechCard(modifier = Modifier.fillMaxWidth(), padding = 12.dp) {
                    StatusNote(
                        text = "PIN 仅对本次配对有效，请在电脑托盘核对设备名称。",
                        tone = Bk.Muted,
                        glyph = BkGlyph.SHIELD
                    )
                }
                Spacer(Modifier.height(18.dp))
            }

            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .background(Bk.Surface.copy(alpha = 0.96f))
                    .padding(horizontal = 20.dp, vertical = 12.dp)
            ) {
                PrimaryAction(
                    text = when {
                        busy && pairingId == null -> "正在请求配对"
                        busy -> "正在确认…"
                        else -> "确认配对"
                    },
                    secondaryText = "配对后可解锁电脑",
                    enabled = pinInput.length == 6 &&
                        pairingId != null &&
                        fingerprintConfirmed &&
                        !busy,
                    busy = busy,
                    glyph = BkGlyph.CHECK,
                    onClick = onConfirm,
                    modifier = Modifier.fillMaxWidth()
                )
                Spacer(Modifier.height(8.dp))
                SecondaryAction(
                    text = "重新发送配对请求",
                    onClick = onResend,
                    enabled = !busy,
                    tone = Bk.Muted,
                    glyph = BkGlyph.REFRESH,
                    modifier = Modifier.fillMaxWidth()
                )
            }
        }
    }
}

@Composable
internal fun ErrorOverlay(
    error: UiError,
    onRetry: () -> Unit,
    onDismiss: () -> Unit
) {
    BkBackground {
        Column(
            modifier = Modifier
                .fillMaxSize()
                .statusBarsPadding()
                .navigationBarsPadding()
                .padding(horizontal = 20.dp)
        ) {
            Spacer(Modifier.height(12.dp))
            Row(
                modifier = Modifier.fillMaxWidth(),
                verticalAlignment = Alignment.CenterVertically
            ) {
                Spacer(Modifier.weight(1f))
                IconAction(
                    glyph = BkGlyph.CLOSE,
                    onClick = onDismiss,
                    tint = Bk.Muted
                )
            }

            Column(
                modifier = Modifier
                    .weight(1f)
                    .verticalScroll(rememberScrollState()),
                horizontalAlignment = Alignment.CenterHorizontally
            ) {
                Spacer(Modifier.height(26.dp))
                GlyphBadge(
                    glyph = BkGlyph.ALERT,
                    tone = Bk.Amber,
                    size = 56.dp
                )
                Spacer(Modifier.height(22.dp))
                Text(
                    text = error.title,
                    color = Bk.Text,
                    fontSize = 24.sp,
                    lineHeight = 30.sp,
                    fontWeight = FontWeight.Bold,
                    textAlign = TextAlign.Center
                )
                Spacer(Modifier.height(9.dp))
                Text(
                    text = error.message,
                    color = Bk.Muted,
                    fontSize = 11.sp,
                    lineHeight = 17.sp,
                    textAlign = TextAlign.Center
                )
                Spacer(Modifier.height(24.dp))
                Column(
                    modifier = Modifier.fillMaxWidth(),
                    verticalArrangement = Arrangement.spacedBy(8.dp)
                ) {
                    error.steps.forEachIndexed { index, step ->
                        StepCard(
                            number = index + 1,
                            title = step.title,
                            detail = step.detail
                        )
                    }
                }
                if (error.code.isNotBlank()) {
                    Spacer(Modifier.height(16.dp))
                    SectionLabel(text = "诊断信息", trailing = error.code)
                }
                Spacer(Modifier.height(18.dp))
            }

            PrimaryAction(
                text = "重新尝试",
                enabled = true,
                glyph = BkGlyph.REFRESH,
                onClick = onRetry,
                modifier = Modifier.fillMaxWidth()
            )
            Spacer(Modifier.height(8.dp))
            SecondaryAction(
                text = "返回解锁主页",
                onClick = onDismiss,
                tone = Bk.Muted,
                glyph = BkGlyph.BACK,
                modifier = Modifier.fillMaxWidth()
            )
            Spacer(Modifier.height(12.dp))
        }
    }
}

@Composable
internal fun SuccessOverlay(
    receipt: UnlockReceipt,
    onDone: () -> Unit
) {
    BkBackground {
        Column(
            modifier = Modifier
                .fillMaxSize()
                .statusBarsPadding()
                .navigationBarsPadding()
                .padding(horizontal = 20.dp)
        ) {
            Spacer(Modifier.height(12.dp))
            Row(
                modifier = Modifier.fillMaxWidth(),
                verticalAlignment = Alignment.CenterVertically
            ) {
                Spacer(Modifier.weight(1f))
                IconAction(
                    glyph = BkGlyph.CLOSE,
                    onClick = onDone,
                    tint = Bk.Muted
                )
            }

            Column(
                modifier = Modifier
                    .weight(1f)
                    .verticalScroll(rememberScrollState()),
                horizontalAlignment = Alignment.CenterHorizontally
            ) {
                Spacer(Modifier.height(24.dp))
                SuccessRing(modifier = Modifier.size(170.dp))
                Spacer(Modifier.height(22.dp))
                Text(
                    text = "已解锁",
                    color = Bk.Text,
                    fontSize = 27.sp,
                    fontWeight = FontWeight.Bold
                )
                Spacer(Modifier.height(5.dp))
                Text(
                    text = "电脑正在进入桌面，请稍候",
                    color = Bk.Muted,
                    fontSize = 11.sp
                )
                Spacer(Modifier.height(24.dp))
                TechCard(modifier = Modifier.fillMaxWidth()) {
                    InfoRow(
                        label = "时间",
                        value = formatReceiptTime(receipt.at),
                        mono = true
                    )
                    InfoRow(
                        label = "设备",
                        value = receipt.target,
                        mono = true
                    )
                    InfoRow(
                        label = "通道",
                        value = receipt.channel
                    )
                    InfoRow(
                        label = "验证",
                        value = "ECDSA P-256 · OK",
                        valueColor = Bk.Good,
                        mono = true
                    )
                }
                Spacer(Modifier.height(16.dp))
                StatusNote(
                    text = "如果电脑仍停留在锁屏界面，请检查 Windows 凭据是否仍然有效。",
                    tone = Bk.Dim,
                    glyph = BkGlyph.LINK
                )
                Spacer(Modifier.height(18.dp))
            }

            PrimaryAction(
                text = "完成",
                enabled = true,
                glyph = BkGlyph.CHECK,
                onClick = onDone,
                modifier = Modifier.fillMaxWidth()
            )
            Spacer(Modifier.height(12.dp))
        }
    }
}

@Composable
internal fun SubmittedOverlay(
    receipt: UnlockReceipt,
    busy: Boolean,
    notice: String,
    onRefresh: () -> Unit,
    onDone: () -> Unit
) {
    BkBackground {
        Column(
            modifier = Modifier
                .fillMaxSize()
                .statusBarsPadding()
                .navigationBarsPadding()
                .padding(horizontal = 20.dp)
        ) {
            Spacer(Modifier.height(12.dp))
            Row(
                modifier = Modifier.fillMaxWidth(),
                verticalAlignment = Alignment.CenterVertically
            ) {
                Spacer(Modifier.weight(1f))
                IconAction(
                    glyph = BkGlyph.CLOSE,
                    onClick = onDone,
                    tint = Bk.Muted
                )
            }

            Column(
                modifier = Modifier
                    .weight(1f)
                    .verticalScroll(rememberScrollState()),
                horizontalAlignment = Alignment.CenterHorizontally
            ) {
                Spacer(Modifier.height(30.dp))
                GlyphBadge(
                    glyph = BkGlyph.LINK,
                    tone = Bk.Amber,
                    size = 64.dp
                )
                Spacer(Modifier.height(22.dp))
                Text(
                    text = "已提交解锁请求",
                    color = Bk.Text,
                    fontSize = 25.sp,
                    fontWeight = FontWeight.Bold,
                    textAlign = TextAlign.Center
                )
                Spacer(Modifier.height(6.dp))
                Text(
                    text = "Windows 尚未返回最终登录结果，电脑可能正在进入桌面。",
                    color = Bk.Muted,
                    fontSize = 11.sp,
                    lineHeight = 17.sp,
                    textAlign = TextAlign.Center
                )
                Spacer(Modifier.height(24.dp))
                TechCard(modifier = Modifier.fillMaxWidth()) {
                    InfoRow(
                        label = "时间",
                        value = formatReceiptTime(receipt.at),
                        mono = true
                    )
                    InfoRow(
                        label = "设备",
                        value = receipt.target,
                        mono = true
                    )
                    InfoRow(
                        label = "通道",
                        value = receipt.channel
                    )
                    InfoRow(
                        label = "请求",
                        value = receipt.requestId?.toString() ?: "-",
                        mono = true
                    )
                    InfoRow(
                        label = "状态",
                        value = "已提交",
                        valueColor = Bk.Amber
                    )
                }
                Spacer(Modifier.height(16.dp))
                StatusNote(
                    text = "请在电脑上确认是否已进入桌面。若仍停留在锁屏，请检查 Windows 凭据或查看 cp.log。",
                    tone = Bk.Dim,
                    glyph = BkGlyph.ALERT
                )
                if (notice.isNotBlank()) {
                    Spacer(Modifier.height(12.dp))
                    StatusNote(
                        text = notice,
                        tone = Bk.Amber,
                        glyph = BkGlyph.REFRESH
                    )
                }
                Spacer(Modifier.height(18.dp))
            }

            PrimaryAction(
                text = if (busy) "正在查询…" else "刷新最终状态",
                enabled = !busy,
                busy = busy,
                glyph = BkGlyph.REFRESH,
                onClick = onRefresh,
                modifier = Modifier.fillMaxWidth()
            )
            Spacer(Modifier.height(12.dp))
        }
    }
}

@Composable
internal fun ConfirmUnpairOverlay(
    busy: Boolean,
    onCancel: () -> Unit,
    onConfirm: () -> Unit
) {
    Box(modifier = Modifier.fillMaxSize()) {
        Box(
            modifier = Modifier
                .fillMaxSize()
                .background(Color.Black.copy(alpha = 0.76f))
                .clickable(
                    interactionSource = remember { MutableInteractionSource() },
                    indication = null,
                    enabled = !busy,
                    onClick = onCancel
                )
        )
        TechCard(
            modifier = Modifier
                .align(Alignment.Center)
                .fillMaxWidth()
                .padding(horizontal = 22.dp),
            padding = 20.dp
        ) {
            GlyphBadge(
                glyph = BkGlyph.TRASH,
                tone = Bk.Coral,
                size = 54.dp,
                modifier = Modifier.align(Alignment.CenterHorizontally)
            )
            Spacer(Modifier.height(16.dp))
            Text(
                text = "解除本机配对？",
                color = Bk.Text,
                fontSize = 20.sp,
                fontWeight = FontWeight.Bold,
                textAlign = TextAlign.Center,
                modifier = Modifier.fillMaxWidth()
            )
            Spacer(Modifier.height(7.dp))
            Text(
                text = "本机私钥会被删除，并通知电脑撤销授权。若电脑离线，撤销请求会在下次连接时重试。",
                color = Bk.Muted,
                fontSize = 10.sp,
                lineHeight = 16.sp,
                textAlign = TextAlign.Center,
                modifier = Modifier.fillMaxWidth()
            )
            Spacer(Modifier.height(18.dp))
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.spacedBy(8.dp)
            ) {
                SecondaryAction(
                    text = "取消",
                    onClick = onCancel,
                    enabled = !busy,
                    tone = Bk.Muted,
                    modifier = Modifier.weight(1f)
                )
                PrimaryAction(
                    text = "解除",
                    enabled = !busy,
                    tone = Bk.Coral,
                    glyph = BkGlyph.TRASH,
                    onClick = onConfirm,
                    modifier = Modifier.weight(1f)
                )
            }
        }
    }
}

@Composable
internal fun NfcKeyNameOverlay(
    value: String,
    onValueChange: (String) -> Unit,
    onCancel: () -> Unit,
    onConfirm: () -> Unit
) {
    Box(modifier = Modifier.fillMaxSize()) {
        Box(
            modifier = Modifier
                .fillMaxSize()
                .background(Color.Black.copy(alpha = 0.76f))
                .clickable(
                    interactionSource = remember { MutableInteractionSource() },
                    indication = null,
                    onClick = onCancel
                )
        )
        TechCard(
            modifier = Modifier
                .align(Alignment.Center)
                .fillMaxWidth()
                .padding(horizontal = 22.dp),
            padding = 20.dp
        ) {
            GlyphBadge(
                glyph = BkGlyph.NFC,
                tone = Bk.Iris,
                size = 52.dp,
                modifier = Modifier.align(Alignment.CenterHorizontally)
            )
            Spacer(Modifier.height(15.dp))
            Text(
                text = "重命名 NFC 钥匙",
                color = Bk.Text,
                fontSize = 20.sp,
                fontWeight = FontWeight.Bold,
                textAlign = TextAlign.Center,
                modifier = Modifier.fillMaxWidth()
            )
            Spacer(Modifier.height(6.dp))
            Text(
                text = "仅保存在本机，用于区分实体卡。",
                color = Bk.Muted,
                fontSize = 10.sp,
                lineHeight = 16.sp,
                textAlign = TextAlign.Center,
                modifier = Modifier.fillMaxWidth()
            )
            Spacer(Modifier.height(16.dp))
            TechTextField(
                value = value,
                onValueChange = onValueChange,
                label = "钥匙名称",
                placeholder = "例如：工牌卡",
                trailingText = "${value.length}/32",
                modifier = Modifier.fillMaxWidth()
            )
            Spacer(Modifier.height(18.dp))
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.spacedBy(8.dp)
            ) {
                SecondaryAction(
                    text = "取消",
                    onClick = onCancel,
                    tone = Bk.Muted,
                    modifier = Modifier.weight(1f)
                )
                PrimaryAction(
                    text = "保存",
                    enabled = value.trim().isNotEmpty(),
                    glyph = BkGlyph.CHECK,
                    onClick = onConfirm,
                    modifier = Modifier.weight(1f)
                )
            }
        }
    }
}

@Composable
internal fun NfcOverwriteOverlay(
    recordCount: Int,
    onCancel: () -> Unit,
    onConfirm: () -> Unit
) {
    Box(modifier = Modifier.fillMaxSize()) {
        Box(
            modifier = Modifier
                .fillMaxSize()
                .background(Color.Black.copy(alpha = 0.76f))
                .clickable(
                    interactionSource = remember { MutableInteractionSource() },
                    indication = null,
                    onClick = onCancel
                )
        )
        TechCard(
            modifier = Modifier
                .align(Alignment.Center)
                .fillMaxWidth()
                .padding(horizontal = 22.dp),
            padding = 20.dp
        ) {
            GlyphBadge(
                glyph = BkGlyph.ALERT,
                tone = Bk.Amber,
                size = 54.dp,
                modifier = Modifier.align(Alignment.CenterHorizontally)
            )
            Spacer(Modifier.height(16.dp))
            Text(
                text = "覆盖卡片内容？",
                color = Bk.Text,
                fontSize = 20.sp,
                fontWeight = FontWeight.Bold,
                textAlign = TextAlign.Center,
                modifier = Modifier.fillMaxWidth()
            )
            Spacer(Modifier.height(7.dp))
            Text(
                text = "检测到 $recordCount 条其他 NDEF 记录",
                color = Bk.Amber,
                fontSize = 10.sp,
                fontFamily = FontFamily.Monospace,
                textAlign = TextAlign.Center,
                modifier = Modifier.fillMaxWidth()
            )
            Spacer(Modifier.height(9.dp))
            Text(
                text = "继续后会清除这张卡原有的 NDEF 数据，并写入 BandKey 身份令牌。此操作不可撤销。",
                color = Bk.Muted,
                fontSize = 10.sp,
                lineHeight = 16.sp,
                textAlign = TextAlign.Center,
                modifier = Modifier.fillMaxWidth()
            )
            Spacer(Modifier.height(18.dp))
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.spacedBy(8.dp)
            ) {
                SecondaryAction(
                    text = "取消",
                    onClick = onCancel,
                    tone = Bk.Muted,
                    modifier = Modifier.weight(1f)
                )
                PrimaryAction(
                    text = "覆盖并绑定",
                    enabled = true,
                    tone = Bk.Amber,
                    glyph = BkGlyph.NFC,
                    onClick = onConfirm,
                    modifier = Modifier.weight(1f)
                )
            }
        }
    }
}

@Composable
internal fun NfcKeyDeleteOverlay(
    record: NfcKeyRecord,
    onCancel: () -> Unit,
    onConfirm: () -> Unit
) {
    Box(modifier = Modifier.fillMaxSize()) {
        Box(
            modifier = Modifier
                .fillMaxSize()
                .background(Color.Black.copy(alpha = 0.76f))
                .clickable(
                    interactionSource = remember { MutableInteractionSource() },
                    indication = null,
                    onClick = onCancel
                )
        )
        TechCard(
            modifier = Modifier
                .align(Alignment.Center)
                .fillMaxWidth()
                .padding(horizontal = 22.dp),
            padding = 20.dp
        ) {
            GlyphBadge(
                glyph = BkGlyph.TRASH,
                tone = Bk.Coral,
                size = 54.dp,
                modifier = Modifier.align(Alignment.CenterHorizontally)
            )
            Spacer(Modifier.height(16.dp))
            Text(
                text = "移除这张 NFC 钥匙？",
                color = Bk.Text,
                fontSize = 20.sp,
                fontWeight = FontWeight.Bold,
                textAlign = TextAlign.Center,
                modifier = Modifier.fillMaxWidth()
            )
            Spacer(Modifier.height(7.dp))
            Text(
                text = "${record.name} · ${record.hint}",
                color = Bk.Iris,
                fontSize = 10.sp,
                fontFamily = FontFamily.Monospace,
                textAlign = TextAlign.Center,
                modifier = Modifier.fillMaxWidth()
            )
            Spacer(Modifier.height(9.dp))
            Text(
                text = "移除后这张卡将无法触发本机解锁。卡片内的随机令牌不会被清除，可重新绑定。",
                color = Bk.Muted,
                fontSize = 10.sp,
                lineHeight = 16.sp,
                textAlign = TextAlign.Center,
                modifier = Modifier.fillMaxWidth()
            )
            Spacer(Modifier.height(18.dp))
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.spacedBy(8.dp)
            ) {
                SecondaryAction(
                    text = "取消",
                    onClick = onCancel,
                    tone = Bk.Muted,
                    modifier = Modifier.weight(1f)
                )
                PrimaryAction(
                    text = "移除",
                    enabled = true,
                    tone = Bk.Coral,
                    glyph = BkGlyph.TRASH,
                    onClick = onConfirm,
                    modifier = Modifier.weight(1f)
                )
            }
        }
    }
}
