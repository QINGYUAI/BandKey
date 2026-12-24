package com.bandkey.app

import android.appwidget.AppWidgetManager
import android.content.ComponentName
import android.os.Bundle
import android.widget.Toast
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Text
import androidx.compose.material3.Switch
import androidx.compose.material3.SwitchDefaults
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.platform.LocalLifecycleOwner
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import kotlinx.coroutines.launch

@Composable
internal fun SettingsScreen(
    theme: BkTheme,
    onThemeChange: (BkTheme) -> Unit,
    mode: String,
    serverUrl: String,
    deviceName: String,
    deviceId: String,
    pcStatus: PcStatus,
    credentialReady: Boolean,
    busy: Boolean,
    status: String,
    nfcKeysCount: Int,
    nfcAvailability: NfcAvailability,
    nfcAutoUnlock: Boolean,
    updateCheck: UpdateCheckResult?,
    onUpdateCheckChange: (UpdateCheckResult?) -> Unit,
    onModeChange: (String) -> Unit,
    onUrlChange: (String) -> Unit,
    onDeviceNameChange: (String) -> Unit,
    onNfcAutoUnlockChange: (Boolean) -> Unit,
    onOpenDevices: () -> Unit,
    onOpenNfcSettings: () -> Unit,
    onRequestUnpair: () -> Unit
) {
    val context = androidx.compose.ui.platform.LocalContext.current
    val updateScope = rememberCoroutineScope()
    val paired = deviceId.isNotEmpty()
    var checkedUpdate by remember(updateCheck) { mutableStateOf(updateCheck) }
    var updateBusy by remember { mutableStateOf(false) }
    var updateDownloading by remember { mutableStateOf(false) }
    var updateProgress by remember { mutableStateOf(0) }
    var downloadedApk by remember { mutableStateOf<VerifiedApk?>(null) }
    var updateMessage by remember {
        mutableStateOf("可手动检查更新，App 启动时每 24 小时自动检查一次。")
    }
    var updateMessageTone by remember { mutableStateOf(Bk.Muted) }
    var nfcLastEvent by remember { mutableStateOf(NfcDiagnostics.lastEvent(context)) }
    var nfcTagIntentState by remember { mutableStateOf(NfcTagIntentAccess.read(context)) }
    val nfcLifecycleOwner = LocalLifecycleOwner.current
    DisposableEffect(nfcLifecycleOwner) {
        val observer = LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_RESUME) {
                nfcLastEvent = NfcDiagnostics.lastEvent(context)
                nfcTagIntentState = NfcTagIntentAccess.read(context)
            }
        }
        nfcLifecycleOwner.lifecycle.addObserver(observer)
        onDispose { nfcLifecycleOwner.lifecycle.removeObserver(observer) }
    }
    val vendorSetupRequired = remember {
        VendorSettings.isXiaomi() || VendorSettings.isHuaweiOrHonor()
    }
    val isXiaomi = remember { VendorSettings.isXiaomi() }
    val openExternal: (String) -> Unit = { url ->
        if (!UpdateManager.openUrl(context, url)) {
            Toast.makeText(context, "无法打开浏览器，请手动访问：$url", Toast.LENGTH_LONG).show()
        }
    }
    val runUpdateCheck: () -> Unit = {
        if (!updateBusy) {
            updateScope.launch {
                updateBusy = true
                updateDownloading = false
                downloadedApk = null
                updateMessage = "正在连接 GitHub Release…"
                updateMessageTone = Bk.Muted
                try {
                    val result = UpdateManager.checkForUpdate()
                    UpdateManager.markCheckCompleted(context)
                    checkedUpdate = result
                    onUpdateCheckChange(result)
                    if (result.hasUpdate) {
                        val canInstall = result.apkUrl != null && result.checksumsUrl != null
                        updateMessage = if (canInstall) {
                            "发现 v${result.latestVersion}，下载后会自动校验 SHA-256。"
                        } else {
                            "发现 v${result.latestVersion}，但 Release 缺少 APK 或校验文件。"
                        }
                        updateMessageTone = if (canInstall) Bk.Good else Bk.Amber
                    } else {
                        updateMessage = "当前 v${result.currentVersion} 已是官方稳定版。"
                        updateMessageTone = Bk.Muted
                    }
                } catch (error: Exception) {
                    updateMessage = "检查失败：${error.message ?: "未知错误"}"
                    updateMessageTone = Bk.Coral
                } finally {
                    updateBusy = false
                }
            }
        }
    }
    val installOrDownloadUpdate: () -> Unit = {
        val result = checkedUpdate
        if (!updateBusy && result != null && result.hasUpdate) {
            updateScope.launch {
                updateBusy = true
                try {
                    var apk = downloadedApk
                    if (apk == null || !apk.file.exists()) {
                        updateDownloading = true
                        updateProgress = 0
                        updateMessage = "正在下载 Android 安装包…"
                        updateMessageTone = Bk.Iris
                        apk = UpdateManager.downloadAndVerify(context, result) { percent ->
                            updateScope.launch { updateProgress = percent }
                        }
                        downloadedApk = apk
                        updateMessage = "下载完成，APK 已通过 SHA-256 校验。"
                        updateMessageTone = Bk.Good
                        updateDownloading = false
                    }

                    val launched = UpdateManager.installApk(context, apk)
                    if (launched) {
                        updateMessage = "已交给系统安装器，请按系统提示完成覆盖安装。"
                        updateMessageTone = Bk.Good
                    } else {
                        updateMessage = "请允许 BandKey 安装未知应用，返回后再次点击安装。"
                        updateMessageTone = Bk.Amber
                    }
                } catch (error: Exception) {
                    updateMessage = "更新失败：${error.message ?: "未知错误"}"
                    updateMessageTone = Bk.Coral
                    updateDownloading = false
                } finally {
                    updateBusy = false
                }
            }
        }
    }
    Column(
        modifier = Modifier
            .fillMaxSize()
            .padding(horizontal = 20.dp)
    ) {
        Spacer(Modifier.height(12.dp))
        BrandHeader(
            statusText = when {
                pcStatus.online -> "电脑在线"
                mode == "ble" -> "蓝牙优先"
                else -> "局域网优先"
            },
            tone = when {
                pcStatus.online -> Bk.Good
                mode == "ble" -> Bk.Mint
                else -> Bk.Iris
            },
            pulsing = false
        )
        Spacer(Modifier.height(16.dp))
        Text(
            text = "设置",
            color = Bk.Text,
            fontSize = 25.sp,
            fontWeight = FontWeight.Bold
        )

        Column(
            modifier = Modifier
                .weight(1f)
                .verticalScroll(rememberScrollState())
                .padding(top = 18.dp)
        ) {
            SectionLabel(text = "外观", modifier = Modifier.revealIn(0))
            Spacer(Modifier.height(8.dp))
            SettingCard(
                title = "界面风格",
                modifier = Modifier.revealIn(1)
            ) {
                SegmentedControl(
                    options = BkTheme.values().map { it.title },
                    selectedIndex = theme.ordinal,
                    onSelect = { index -> onThemeChange(BkTheme.values()[index]) },
                    modifier = Modifier.fillMaxWidth()
                )
            }
            Spacer(Modifier.height(18.dp))

            SectionLabel(text = "连接方式", modifier = Modifier.revealIn(2))
            Spacer(Modifier.height(8.dp))
            SegmentedControl(
                options = listOf("蓝牙优先", "局域网"),
                selectedIndex = if (mode == "ble") 0 else 1,
                onSelect = { index ->
                    onModeChange(if (index == 0) "ble" else "wifi")
                },
                modifier = Modifier
                    .fillMaxWidth()
                    .revealIn(3)
            )
            Spacer(Modifier.height(12.dp))

            SettingCard(
                title = "蓝牙 LE",
                modifier = Modifier.revealIn(4),
                subtitle = "失败时自动回退局域网。",
                statusText = if (mode == "ble") "优先" else "备用",
                statusTone = if (mode == "ble") Bk.Good else Bk.Muted
            ) {
                InfoRow(label = "设备发现", value = "BandKey 广播 / 自动扫描")
                InfoRow(label = "失败回退", value = "TCP 47321", mono = true)
                InfoRow(
                    label = "当前设备名",
                    value = deviceName.ifBlank { "我的手机" },
                    valueColor = Bk.Iris
                )
            }

            Spacer(Modifier.height(12.dp))
            SettingCard(
                title = "服务地址",
                modifier = Modifier.revealIn(5),
                subtitle = "局域网回退与 WebSocket 调试。",
                statusText = if (mode == "wifi") "当前" else "备用",
                statusTone = if (mode == "wifi") Bk.Iris else Bk.Muted
            ) {
                TechTextField(
                    value = serverUrl,
                    onValueChange = onUrlChange,
                    label = "WebSocket 地址",
                    placeholder = "ws://电脑IP:23234/bandkey",
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Uri),
                    modifier = Modifier.fillMaxWidth()
                )
                Spacer(Modifier.height(10.dp))
                StatusNote(
                    text = "留空时自动通过 UDP 发现电脑；也可填写 WebSocket 地址指定连接目标。",
                    tone = Bk.Dim,
                    glyph = BkGlyph.LINK
                )
            }

            Spacer(Modifier.height(12.dp))
            SettingCard(
                title = "设备名称",
                modifier = Modifier.revealIn(6),
                subtitle = "显示在电脑托盘与配对弹窗。"
            ) {
                TechTextField(
                    value = deviceName,
                    onValueChange = onDeviceNameChange,
                    label = "电脑端显示名称",
                    placeholder = "我的手机",
                    trailingText = "${deviceName.length}/64",
                    modifier = Modifier.fillMaxWidth()
                )
            }

            Spacer(Modifier.height(18.dp))
            SectionLabel(text = "NFC 自动解锁")
            Spacer(Modifier.height(8.dp))
            SettingCard(
                title = "自动解锁",
                subtitle = "贴卡后直接验签，息屏能力由系统决定。",
                statusText = if (nfcAutoUnlock) "已开启" else "已关闭",
                statusTone = if (nfcAutoUnlock) Bk.Good else Bk.Muted
            ) {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Text(
                        text = "自动请求电脑解锁",
                        color = Bk.Text,
                        fontSize = 13.sp,
                        fontWeight = FontWeight.SemiBold,
                        modifier = Modifier.weight(1f)
                    )
                    Spacer(Modifier.width(12.dp))
                    Switch(
                        checked = nfcAutoUnlock,
                        onCheckedChange = onNfcAutoUnlockChange,
                        colors = SwitchDefaults.colors(
                            checkedThumbColor = Bk.AccentInk,
                            checkedTrackColor = Bk.Mint,
                            uncheckedThumbColor = Bk.Muted,
                            uncheckedTrackColor = Bk.Surface2,
                            uncheckedBorderColor = Bk.LineStrong
                        )
                    )
                }
                Spacer(Modifier.height(8.dp))
                InfoRow(
                    label = "已绑定 NFC 钥匙",
                    value = "$nfcKeysCount / ${NfcKeyStore.MAX_KEYS}",
                    valueColor = if (nfcKeysCount > 0) Bk.Good else Bk.Amber
                )
                InfoRow(
                    label = "系统 NFC",
                    value = when (nfcAvailability) {
                        NfcAvailability.READY -> "已开启"
                        NfcAvailability.DISABLED -> "已关闭"
                        NfcAvailability.UNSUPPORTED -> "不支持"
                    },
                    valueColor = when (nfcAvailability) {
                        NfcAvailability.READY -> Bk.Good
                        NfcAvailability.DISABLED -> Bk.Amber
                        NfcAvailability.UNSUPPORTED -> Bk.Coral
                    }
                )
                InfoRow(
                    label = "系统分发",
                    value = "NDEF 优先 / TECH 兜底",
                    valueColor = Bk.Good
                )
                InfoRow(
                    label = "NFC 启动权限",
                    value = when {
                        !nfcTagIntentState.nfcAvailable -> "无 NFC 硬件"
                        !nfcTagIntentState.preferenceSupported -> "系统未限制"
                        nfcTagIntentState.allowed -> "已允许"
                        else -> "已禁止"
                    },
                    valueColor = when {
                        !nfcTagIntentState.nfcAvailable -> Bk.Coral
                        !nfcTagIntentState.preferenceSupported -> Bk.Muted
                        nfcTagIntentState.allowed -> Bk.Good
                        else -> Bk.Coral
                    }
                )
                InfoRow(
                    label = "上次卡片事件",
                    value = nfcLastEvent?.let {
                        SimpleDateFormat("HH:mm:ss", Locale.getDefault()).format(Date(it.at))
                    } ?: "未收到",
                    valueColor = if (nfcLastEvent == null) Bk.Amber else Bk.Good
                )
                InfoRow(
                    label = "生效场景",
                    value = "亮屏锁屏 / 息屏（视机型）",
                    valueColor = Bk.Iris
                )
                val lastEvent = nfcLastEvent
                if (lastEvent != null) {
                    Spacer(Modifier.height(8.dp))
                    StatusNote(
                        text = "上次事件：${lastEvent.action} · ${lastEvent.detail}",
                        tone = Bk.Dim,
                        glyph = BkGlyph.NFC
                    )
                }

                if (nfcKeysCount == 0) {
                    Spacer(Modifier.height(10.dp))
                    StatusNote(
                        text = "还没有绑定 NFC 钥匙。请先在设备页写入并绑定一张 NDEF 卡。",
                        tone = Bk.Amber,
                        glyph = BkGlyph.NFC
                    )
                    Spacer(Modifier.height(8.dp))
                    SecondaryAction(
                        text = "前往设备页绑定",
                        onClick = onOpenDevices,
                        glyph = BkGlyph.NFC,
                        modifier = Modifier.fillMaxWidth()
                    )
                }

                if (!nfcTagIntentState.allowed) {
                    Spacer(Modifier.height(8.dp))
                    StatusNote(
                        text = "系统已禁止 BandKey 接收 NFC 卡片事件。Android 16 及以上会在「通过 NFC 启动」中按应用管控，关闭后贴卡不会启动任何 BandKey 页面。",
                        tone = Bk.Coral,
                        glyph = BkGlyph.ALERT
                    )
                    Spacer(Modifier.height(8.dp))
                    SecondaryAction(
                        text = "允许 BandKey 通过 NFC 启动",
                        onClick = {
                            if (!NfcTagIntentAccess.openSettings(context)) {
                                Toast.makeText(
                                    context,
                                    "无法打开 NFC 启动权限页，请前往 设置 → 应用 → 特殊应用权限 → 通过 NFC 启动",
                                    Toast.LENGTH_LONG
                                ).show()
                            }
                        },
                        glyph = BkGlyph.NFC,
                        modifier = Modifier.fillMaxWidth()
                    )
                }

                Spacer(Modifier.height(8.dp))
                SecondaryAction(
                    text = "检查锁屏 NFC 与系统设置",
                    onClick = onOpenNfcSettings,
                    glyph = BkGlyph.SETTINGS,
                    modifier = Modifier.fillMaxWidth()
                )

                if (nfcAutoUnlock && nfcKeysCount > 0 && nfcLastEvent == null) {
                    Spacer(Modifier.height(8.dp))
                    StatusNote(
                        text = "还没有收到系统 NFC 分发。贴卡后这里仍显示「未收到」，表示事件没有交给 BandKey，请优先开启系统「锁屏时使用 NFC」。",
                        tone = Bk.Amber,
                        glyph = BkGlyph.ALERT
                    )
                }

                Spacer(Modifier.height(8.dp))
                StatusNote(
                    text = "Android 通常只在屏幕解锁后扫描 NFC，部分厂商才支持锁屏/息屏读取。若息屏贴卡无反应，请先点亮屏幕并保持锁屏再贴卡，以区分系统限制和 App 读卡问题。",
                    tone = Bk.Dim,
                    glyph = BkGlyph.SHIELD
                )

                if (vendorSetupRequired) {
                    Spacer(Modifier.height(8.dp))
                    StatusNote(
                        text = if (isXiaomi) {
                            "小米 / HyperOS 若贴卡无反应，请开启系统 NFC 的「锁屏时使用 NFC」，并允许 BandKey「后台弹出界面 / 锁屏显示」、自启动，电池策略设为「无限制」。"
                        } else {
                            "若贴卡完全没有反应，请在应用权限中允许「后台弹出界面 / 锁屏显示」，并开启系统 NFC 的「锁屏时使用 NFC」。"
                        },
                        tone = Bk.Amber,
                        glyph = BkGlyph.ALERT
                    )
                    if (isXiaomi) {
                        Spacer(Modifier.height(8.dp))
                        SecondaryAction(
                            text = "小米自启动与后台权限",
                            onClick = { VendorSettings.openAutoStart(context) },
                            glyph = BkGlyph.SETTINGS,
                            modifier = Modifier.fillMaxWidth()
                        )
                        Spacer(Modifier.height(6.dp))
                        SecondaryAction(
                            text = "小米锁屏显示与权限",
                            onClick = { VendorSettings.openPermissionEditor(context) },
                            glyph = BkGlyph.SHIELD,
                            modifier = Modifier.fillMaxWidth()
                        )
                        Spacer(Modifier.height(6.dp))
                        SecondaryAction(
                            text = "小米省电策略",
                            onClick = { VendorSettings.openBatterySettings(context) },
                            glyph = BkGlyph.LINK,
                            modifier = Modifier.fillMaxWidth()
                        )
                        Spacer(Modifier.height(6.dp))
                        SecondaryAction(
                            text = "默认触碰付款应用",
                            onClick = { VendorSettings.openNfcPaymentSettings(context) },
                            glyph = BkGlyph.NFC,
                            modifier = Modifier.fillMaxWidth()
                        )
                    } else {
                        Spacer(Modifier.height(8.dp))
                        SecondaryAction(
                            text = "打开应用权限设置",
                            onClick = { VendorSettings.openAppDetails(context) },
                            glyph = BkGlyph.SETTINGS,
                            modifier = Modifier.fillMaxWidth()
                        )
                    }
                }
            }

            Spacer(Modifier.height(18.dp))
            SectionLabel(text = "桌面小组件")
            Spacer(Modifier.height(8.dp))
            SettingCard(
                title = "桌面卡片",
                subtitle = "在桌面查看状态并一键解锁。"
            ) {
                InfoRow(
                    label = "组件尺寸",
                    value = "2 × 1 至 4 × 3（可调整）",
                    valueColor = Bk.Iris
                )
                InfoRow(
                    label = "快捷操作",
                    value = "解锁 / 打开应用 / NFC 开关"
                )
                if (isXiaomi) {
                    InfoRow(
                        label = "小米桌面",
                        value = "专属 2 × 2 卡片",
                        valueColor = Bk.Good
                    )
                    InfoRow(
                        label = "小米小部件中心",
                        value = "需平台审核",
                        valueColor = Bk.Amber
                    )
                }
                Spacer(Modifier.height(10.dp))
                SecondaryAction(
                    text = if (isXiaomi) "添加小米 2×2 卡片" else "添加到桌面",
                    onClick = {
                        val manager = AppWidgetManager.getInstance(context)
                        val provider = ComponentName(
                            context,
                            if (isXiaomi) {
                                BandKeyMiuiWidgetProvider::class.java
                            } else {
                                BandKeyWidgetProvider::class.java
                            }
                        )
                        val extras = if (isXiaomi) {
                            Bundle().apply {
                                putString("addType", "appWidgetDetail")
                                putString(
                                    "widgetName",
                                    "${context.packageName}/${BandKeyMiuiWidgetProvider::class.java.name}"
                                )
                            }
                        } else {
                            null
                        }
                        val pinned = if (manager.isRequestPinAppWidgetSupported) {
                            runCatching {
                                manager.requestPinAppWidget(provider, extras, null)
                            }.getOrDefault(false)
                        } else {
                            false
                        }
                        if (!pinned) {
                            Toast.makeText(
                                context,
                                "当前桌面不支持自动添加，请长按桌面选择「添加小部件 / 微件」手动添加",
                                Toast.LENGTH_LONG
                            ).show()
                        }
                    },
                    glyph = BkGlyph.SHIELD,
                    modifier = Modifier.fillMaxWidth()
                )
                if (isXiaomi) {
                    Spacer(Modifier.height(6.dp))
                    SecondaryAction(
                        text = "兼容：添加安卓小组件",
                        onClick = {
                            val manager = AppWidgetManager.getInstance(context)
                            val provider = ComponentName(
                                context,
                                BandKeyWidgetProvider::class.java
                            )
                            val pinned = manager.isRequestPinAppWidgetSupported &&
                                runCatching {
                                    manager.requestPinAppWidget(provider, null, null)
                                }.getOrDefault(false)
                            if (!pinned) {
                                Toast.makeText(
                                    context,
                                    "请长按桌面 → 添加小部件 → 安卓小部件 → BandKey",
                                    Toast.LENGTH_LONG
                                ).show()
                            }
                        },
                        glyph = BkGlyph.LINK,
                        modifier = Modifier.fillMaxWidth()
                    )
                }
                Spacer(Modifier.height(8.dp))
                StatusNote(
                    text = if (isXiaomi) {
                        "小米桌面会弹出添加确认；若未出现，请长按桌面 → 添加小部件 → BandKey 选择小米 2×2 卡片。"
                    } else {
                        "部分启动器会弹出确认窗口；添加后可长按组件调整大小。"
                    },
                    tone = Bk.Dim,
                    glyph = BkGlyph.LINK
                )
            }

            Spacer(Modifier.height(18.dp))
            SectionLabel(text = "安全")
            Spacer(Modifier.height(8.dp))
            SettingCard(
                title = "安全参数",
                subtitle = "私钥仅存于本机 Keystore。",
                statusText = "已验证",
                statusTone = Bk.Good
            ) {
                InfoRow(label = "签名算法", value = "ECDSA P-256", mono = true)
                InfoRow(label = "私钥存储", value = "Android Keystore", mono = true)
                InfoRow(label = "反重放", value = "随机数 + 时间戳")
                InfoRow(
                    label = "配对状态",
                    value = if (paired) "已绑定" else "未绑定",
                    valueColor = if (paired) Bk.Good else Bk.Amber
                )
            }

            Spacer(Modifier.height(12.dp))
            SettingCard(
                title = "Windows 凭据",
                subtitle = "由电脑端保存与提交。",
                statusText = if (credentialReady) "已保存" else "待确认",
                statusTone = if (credentialReady) Bk.Good else Bk.Amber
            ) {
                InfoRow(
                    label = "存放位置",
                    value = "电脑本机 · DPAPI",
                    valueColor = Bk.Good
                )
                InfoRow(label = "手机保存", value = "否")
                StatusNote(
                    text = "如果 Windows 密码变更，需要在电脑托盘重新设置解锁凭据。",
                    tone = Bk.Dim,
                    glyph = BkGlyph.KEY
                )
            }

            Spacer(Modifier.height(18.dp))
            SectionLabel(text = "更新")
            Spacer(Modifier.height(8.dp))
            val hasUpdate = checkedUpdate?.hasUpdate == true
            val canInstallUpdate = hasUpdate &&
                checkedUpdate?.apkUrl != null &&
                checkedUpdate?.checksumsUrl != null
            SettingCard(
                title = "软件更新",
                subtitle = "从 GitHub Release 检查，安装前校验 SHA-256。",
                statusText = when {
                    updateDownloading -> "下载中"
                    updateBusy -> "检查中"
                    hasUpdate -> "有新版本"
                    checkedUpdate != null -> "已是最新"
                    else -> "未检查"
                },
                statusTone = when {
                    updateDownloading -> Bk.Iris
                    updateBusy -> Bk.Amber
                    hasUpdate -> Bk.Good
                    checkedUpdate != null -> Bk.Muted
                    else -> Bk.Iris
                }
            ) {
                InfoRow(
                    label = "当前版本",
                    value = "v${BuildConfig.VERSION_NAME}",
                    mono = true
                )
                InfoRow(
                    label = "官方最新版",
                    value = checkedUpdate?.let { "v${it.latestVersion}" } ?: "待检查",
                    valueColor = if (hasUpdate) Bk.Good else Bk.Muted,
                    mono = true
                )
                InfoRow(label = "发布渠道", value = "GitHub Releases")
                InfoRow(label = "自动检查", value = "启动时 / 每 24 小时")
                InfoRow(
                    label = "完整性校验",
                    value = "SHA-256",
                    valueColor = Bk.Good,
                    mono = true
                )

                if (updateDownloading) {
                    Spacer(Modifier.height(8.dp))
                    Box(
                        modifier = Modifier
                            .fillMaxWidth()
                            .height(6.dp)
                            .clip(RoundedCornerShape(3.dp))
                            .background(Bk.Surface2)
                    ) {
                        Box(
                            modifier = Modifier
                                .fillMaxWidth(updateProgress.coerceIn(0, 100) / 100f)
                                .fillMaxHeight()
                                .background(Bk.Mint)
                        )
                    }
                    Spacer(Modifier.height(5.dp))
                    Text(
                        text = "下载中 · ${updateProgress.coerceIn(0, 100)}%",
                        color = Bk.Dim,
                        fontSize = 9.sp
                    )
                }

                Spacer(Modifier.height(8.dp))
                StatusNote(
                    text = updateMessage,
                    tone = updateMessageTone,
                    glyph = when {
                        hasUpdate -> BkGlyph.REFRESH
                        updateMessageTone == Bk.Coral -> BkGlyph.ALERT
                        else -> BkGlyph.CHECK
                    }
                )
                Spacer(Modifier.height(10.dp))
                if (canInstallUpdate) {
                    PrimaryAction(
                        text = when {
                            updateDownloading -> "正在下载更新"
                            downloadedApk != null -> "安装 v${checkedUpdate?.latestVersion}"
                            else -> "下载并安装 v${checkedUpdate?.latestVersion}"
                        },
                        secondaryText = "APK · SHA-256 校验",
                        enabled = !updateBusy,
                        busy = updateDownloading,
                        glyph = BkGlyph.REFRESH,
                        onClick = installOrDownloadUpdate,
                        modifier = Modifier.fillMaxWidth()
                    )
                    Spacer(Modifier.height(8.dp))
                    SecondaryAction(
                        text = "重新检查更新",
                        onClick = runUpdateCheck,
                        enabled = !updateBusy,
                        glyph = BkGlyph.REFRESH,
                        modifier = Modifier.fillMaxWidth()
                    )
                } else {
                    SecondaryAction(
                        text = if (updateBusy) "正在检查更新" else "检查更新",
                        onClick = runUpdateCheck,
                        enabled = !updateBusy,
                        glyph = BkGlyph.REFRESH,
                        modifier = Modifier.fillMaxWidth()
                    )
                }
                if (checkedUpdate != null) {
                    Spacer(Modifier.height(8.dp))
                    SecondaryAction(
                        text = "查看版本说明",
                        onClick = {
                            openExternal(checkedUpdate?.releaseUrl ?: UpdateManager.RELEASES_URL)
                        },
                        glyph = BkGlyph.LINK,
                        modifier = Modifier.fillMaxWidth()
                    )
                }
            }

            Spacer(Modifier.height(18.dp))
            SectionLabel(text = "关于")
            Spacer(Modifier.height(8.dp))
            SettingCard(
                title = "仓库与文档",
                subtitle = "源码、文档与问题反馈。"
            ) {
                InfoRow(
                    label = "项目仓库",
                    value = "QINGYUAI / BandKey",
                    valueColor = Bk.Iris
                )
                Spacer(Modifier.height(6.dp))
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.spacedBy(8.dp)
                ) {
                    SecondaryAction(
                        text = "仓库首页",
                        onClick = { openExternal(UpdateManager.REPOSITORY_URL) },
                        glyph = BkGlyph.LINK,
                        modifier = Modifier.weight(1f)
                    )
                    SecondaryAction(
                        text = "使用文档",
                        onClick = { openExternal(UpdateManager.DOCS_URL) },
                        glyph = BkGlyph.SHIELD,
                        modifier = Modifier.weight(1f)
                    )
                }
                Spacer(Modifier.height(8.dp))
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.spacedBy(8.dp)
                ) {
                    SecondaryAction(
                        text = "最新版本",
                        onClick = { openExternal(UpdateManager.RELEASES_URL) },
                        glyph = BkGlyph.CHECK,
                        modifier = Modifier.weight(1f)
                    )
                    SecondaryAction(
                        text = "问题反馈",
                        onClick = { openExternal(UpdateManager.ISSUES_URL) },
                        glyph = BkGlyph.ALERT,
                        modifier = Modifier.weight(1f)
                    )
                }
                Spacer(Modifier.height(8.dp))
                StatusNote(
                    text = "更新不会静默安装，始终由系统安装器确认。",
                    tone = Bk.Dim,
                    glyph = BkGlyph.LINK
                )
            }

            if (paired) {
                Spacer(Modifier.height(18.dp))
                SecondaryAction(
                    text = "解除本机配对",
                    onClick = onRequestUnpair,
                    tone = Bk.Coral,
                    glyph = BkGlyph.TRASH,
                    enabled = !busy,
                    modifier = Modifier.fillMaxWidth()
                )
            }

            Spacer(Modifier.height(18.dp))
            StatusNote(text = status, tone = Bk.Dim)
            Spacer(Modifier.height(24.dp))
        }
    }
}

@Composable
internal fun BrandHeader(
    statusText: String,
    tone: Color,
    pulsing: Boolean
) {
    Row(
        modifier = Modifier.fillMaxWidth(),
        verticalAlignment = Alignment.CenterVertically
    ) {
        Box(
            modifier = Modifier
                .size(36.dp)
                .clip(RoundedCornerShape(11.dp))
                .background(Bk.Mint),
            contentAlignment = Alignment.Center
        ) {
            BkIcon(
                glyph = BkGlyph.SHIELD,
                tint = Bk.AccentInk,
                modifier = Modifier.size(19.dp)
            )
        }
        Spacer(Modifier.width(10.dp))
        Text(
            text = "BandKey",
            color = Bk.Text,
            fontSize = 14.sp,
            fontWeight = FontWeight.SemiBold
        )
        Spacer(Modifier.weight(1f))
        StatusPill(
            text = statusText,
            tone = tone,
            pulsing = pulsing
        )
    }
}
