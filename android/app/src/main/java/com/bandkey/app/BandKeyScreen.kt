package com.bandkey.app

import android.nfc.Tag
import android.widget.Toast
import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.slideInVertically
import androidx.compose.animation.slideOutVertically
import androidx.compose.animation.togetherWith
import androidx.compose.animation.core.tween
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp
import androidx.compose.ui.platform.LocalLifecycleOwner
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import java.security.KeyPair
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import org.json.JSONObject

@Composable
internal fun BandKeyScreen(
    initialMode: String,
    initialTheme: BkTheme,
    onThemeChange: (BkTheme) -> Unit,
    initialUrl: String,
    initialDeviceName: String,
    initialUnlockChannel: String,
    initialNfcAutoUnlock: Boolean,
    onModeChange: (String) -> Unit,
    onUrlChange: (String) -> Unit,
    onDeviceNameChange: (String) -> Unit,
    onUnlockChannelChange: (String) -> Unit,
    onNfcAutoUnlockChange: (Boolean) -> Unit,
    onNeedBlePermissions: () -> Unit,
    nfcAvailabilityProvider: () -> NfcAvailability,
    onStartNfcReader: ((Tag) -> Unit) -> NfcAvailability,
    onStopNfcReader: () -> Unit,
    onOpenNfcSettings: () -> Unit
) {
    val scope = rememberCoroutineScope()
    val context = androidx.compose.ui.platform.LocalContext.current
    val pairingStore = remember { PairingStore(context) }
    val nfcKeyStore = remember { NfcKeyStore(context) }

    var tab by remember { mutableStateOf(MainTab.UNLOCK) }
    var theme by remember { mutableStateOf(initialTheme) }
    var mode by remember { mutableStateOf(initialMode) }
    var serverUrl by remember { mutableStateOf(initialUrl) }
    var deviceName by remember { mutableStateOf(initialDeviceName) }
    var unlockChannel by remember { mutableStateOf(initialUnlockChannel) }
    var nfcAutoUnlock by remember { mutableStateOf(initialNfcAutoUnlock) }
    var status by remember { mutableStateOf("等待建立安全通道") }
    var keyPair by remember { mutableStateOf<KeyPair?>(null) }
    var deviceId by remember { mutableStateOf("") }
    var pairedAt by remember { mutableStateOf(0L) }
    var pairingId by remember { mutableStateOf<String?>(null) }
    var pairingChallenge by remember { mutableStateOf<PairingChallenge?>(null) }
    var fingerprintConfirmed by remember { mutableStateOf(false) }
    var pinInput by remember { mutableStateOf("") }
    var pairError by remember { mutableStateOf<String?>(null) }
    var pairingRemaining by remember { mutableStateOf(300) }
    var busy by remember { mutableStateOf(false) }
    var pcStatus by remember { mutableStateOf(PcStatus()) }
    var statusRefreshing by remember { mutableStateOf(false) }
    var activeChannel by remember { mutableStateOf<String?>(null) }
    var showPairing by remember { mutableStateOf(false) }
    var pendingUnpair by remember { mutableStateOf(false) }
    var uiError by remember { mutableStateOf<UiError?>(null) }
    var receipt by remember { mutableStateOf<UnlockReceipt?>(null) }
    var receiptNotice by remember { mutableStateOf("") }
    var nfcAvailability by remember { mutableStateOf(nfcAvailabilityProvider()) }
    var nfcKeys by remember { mutableStateOf<List<NfcKeyRecord>>(emptyList()) }
    var nfcPhase by remember { mutableStateOf(NfcPhase.IDLE) }
    var nfcScanPurpose by remember { mutableStateOf<NfcScanPurpose?>(null) }
    var nfcNotice by remember { mutableStateOf("") }
    var nfcRejectedHint by remember { mutableStateOf("") }
    var nfcRenameTarget by remember { mutableStateOf<NfcKeyRecord?>(null) }
    var nfcRenameValue by remember { mutableStateOf("") }
    var nfcDeleteTarget by remember { mutableStateOf<NfcKeyRecord?>(null) }
    var nfcOverwriteTarget by remember { mutableStateOf<NfcOverwriteTarget?>(null) }
    var nfcLastPurpose by remember { mutableStateOf(NfcScanPurpose.UNLOCK) }
    var updateCheck by remember { mutableStateOf(UpdateManager.latestCheck) }

    val credentialReady = pcStatus.online
        && pcStatus.paired
        && pcStatus.credentialSet
        && !pcStatus.credentialRejected

    LaunchedEffect(Unit) {
        val record = withContext(Dispatchers.IO) { pairingStore.load() }
        if (record != null) {
            runCatching { record.toKeyPair() }
                .onSuccess { loaded ->
                    keyPair = loaded
                    deviceId = record.deviceId
                    pairedAt = record.pairedAt
                    deviceName = forName(record.deviceName, initialDeviceName)
                    status = "已加载本机配对信息，可直接解锁"
                }
                .onFailure {
                    status = "配对信息已损坏，请重新配对"
                }
        }
    }

    LaunchedEffect(Unit) {
        val result = UpdateManager.autoCheckIfDue(context)
        if (result != null) {
            updateCheck = result
            if (result.hasUpdate) {
                Toast.makeText(
                    context,
                    "发现 BandKey v${result.latestVersion} 更新",
                    Toast.LENGTH_LONG
                ).show()
            }
        }
    }

    LaunchedEffect(nfcKeyStore) {
        nfcKeys = withContext(Dispatchers.IO) { nfcKeyStore.load() }
        nfcAvailability = nfcAvailabilityProvider()
        if (!nfcKeys.isEmpty()) {
            nfcNotice = "已加载 ${nfcKeys.size} 张 NFC 钥匙"
        }
    }

    LaunchedEffect(tab) {
        if (tab == MainTab.SETTINGS) {
            nfcAutoUnlock = BackgroundUnlock.isNfcAutoUnlockEnabled(context)
            nfcAvailability = nfcAvailabilityProvider()
        }
    }

    LaunchedEffect(showPairing, pairingId) {
        if (!showPairing || pairingId == null) {
            return@LaunchedEffect
        }
        if (pairingRemaining <= 0) {
            pairingId = null
            pairingChallenge = null
            pairError = "PIN 已过期，请重新发送配对请求"
            return@LaunchedEffect
        }

        while (showPairing && pairingId != null && pairingRemaining > 0) {
            delay(1_000)
            pairingRemaining = (pairingRemaining - 1).coerceAtLeast(0)
        }
        if (pairingRemaining == 0 && pairingId != null) {
            pairingId = null
            pairingChallenge = null
            pairError = "PIN 已过期，请重新发送配对请求"
            status = "配对 PIN 已过期"
        }
    }

    suspend fun runWithTransport(
        updateUi: Boolean = true,
        block: suspend (ProtocolClient) -> Unit
    ) {
        val primary = if (mode == "ble") {
            ProtocolClient(BleTransport(context))
        } else if (serverUrl.isNotBlank()) {
            ProtocolClient(WebSocketTransport(serverUrl))
        } else {
            ProtocolClient(LanTransport())
        }

        try {
            block(primary)
            if (updateUi) {
                activeChannel = if (mode == "ble") "ble" else "lan"
            }
        } catch (first: Exception) {
            if (mode != "ble" || first is ProtocolException) {
                throw first
            }

            if (updateUi) {
                status = "蓝牙通道不可用，尝试局域网备用通道…"
            }
            val fallback = ProtocolClient(LanTransport(hostFromUrl(serverUrl)))
            try {
                block(fallback)
                if (updateUi) {
                    activeChannel = "lan"
                }
            } catch (second: Exception) {
                if (updateUi) {
                    activeChannel = null
                }
                if (second is ProtocolException) {
                    throw second
                }
                throw TransportException(
                    "${second.message}（蓝牙：${first.message}）",
                    second
                )
            } finally {
                fallback.close()
            }
        } finally {
            primary.close()
        }
    }

    fun applyServerStatus(payload: JSONObject) {
        pcStatus = PcStatus(
            online = payload.optBoolean("online", true),
            checked = true,
            paired = payload.optBoolean("paired"),
            revoked = payload.optBoolean("revoked"),
            credentialSet = payload.optBoolean("credentialSet"),
            credentialRejected = payload.optBoolean("credentialRejected"),
            credentialProviderConnected = payload.optBoolean("credentialProviderConnected"),
            isLocked = payload.optBoolean("isLocked"),
            unlockReady = payload.optBoolean("unlockReady"),
            pcName = payload.optString("pcName", ""),
            serverVersion = payload.optString("serverVersion", ""),
            protocolVersion = payload.optInt("protocolVersion", 1)
        )
        status = when {
            pcStatus.protocolVersion < 2 -> "电脑服务版本过旧，请升级 BandKey 后再试"
            else -> pcStatusSummary(pcStatus)
        }
    }

    fun applyLegacyServerStatus() {
        pcStatus = pcStatus.copy(
            online = true,
            checked = true,
            paired = true,
            revoked = false,
            credentialProviderConnected = false,
            isLocked = false,
            unlockReady = false,
            protocolVersion = 1
        )
        status = "电脑服务版本过旧，请升级电脑端 BandKey 后再试"
    }

    fun refreshStatus() {
        if (busy || statusRefreshing || keyPair == null || deviceId.isEmpty()) {
            return
        }

        scope.launch {
            statusRefreshing = true
            try {
                runWithTransport { client ->
                    val response = client.serverStatus(deviceId)
                    applyServerStatus(response.getJSONObject("payload"))
                }
            } catch (e: CancellationException) {
                throw e
            } catch (e: ProtocolException) {
                if (e.message.orEmpty().contains("unknown_type")) {
                    applyLegacyServerStatus()
                } else {
                    pcStatus = pcStatus.copy(
                        online = false,
                        checked = true,
                        credentialProviderConnected = false,
                        isLocked = false,
                        unlockReady = false
                    )
                    activeChannel = null
                    status = "电脑离线，等待重新连接"
                }
            } catch (e: Exception) {
                pcStatus = pcStatus.copy(
                    online = false,
                    checked = true,
                    credentialProviderConnected = false,
                    isLocked = false,
                    unlockReady = false
                )
                activeChannel = null
                status = "电脑离线，等待重新连接"
            } finally {
                statusRefreshing = false
            }
        }
    }

    LaunchedEffect(keyPair, deviceId) {
        if (keyPair != null && deviceId.isNotEmpty()) {
            refreshStatus()
        }
    }

    val lifecycleOwner = LocalLifecycleOwner.current
    val currentRefreshStatus by rememberUpdatedState { refreshStatus() }
    DisposableEffect(lifecycleOwner) {
        val observer = LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_RESUME) {
                currentRefreshStatus()
            }
        }
        lifecycleOwner.lifecycle.addObserver(observer)
        onDispose { lifecycleOwner.lifecycle.removeObserver(observer) }
    }

    fun startPairing() {
        if (busy) {
            return
        }
        if (mode == "ble") {
            onNeedBlePermissions()
        }
        onModeChange(mode)
        onUrlChange(serverUrl)
        pairError = null
        uiError = null
        pinInput = ""
        pairingId = null
        pairingChallenge = null
        fingerprintConfirmed = false
        pairingRemaining = 300
        activeChannel = null

        scope.launch {
            busy = true
            status = if (mode == "ble") "正在扫描电脑蓝牙…" else "正在连接服务…"
            try {
                val deviceInstallId = withContext(Dispatchers.IO) { pairingStore.installId() }
                runWithTransport { client ->
                    val pair = Crypto.generateKeyPair()
                    val challenge = client.pairChallenge(
                        pair,
                        deviceName.ifBlank { "我的手机" },
                        deviceInstallId
                    )
                    keyPair = pair
                    pairingChallenge = challenge
                    pairingId = challenge.pairingId
                    pairingRemaining = 300
                    status = "请核对手机与电脑托盘显示的身份指纹，再输入 PIN"
                }
            } catch (e: Exception) {
                val mapped = pairingError(e.message.orEmpty())
                pairError = mapped
                status = mapped
            } finally {
                busy = false
            }
        }
    }

    fun openPairing() {
        if (busy) {
            return
        }
        tab = MainTab.UNLOCK
        pendingUnpair = false
        showPairing = true
        startPairing()
    }

    fun closePairing() {
        if (busy && pairingId != null) {
            return
        }
        showPairing = false
        pairingId = null
        pairingChallenge = null
        fingerprintConfirmed = false
        pinInput = ""
        pairError = null
        pairingRemaining = 300
    }

    fun confirmPairing() {
        val id = pairingId ?: return
        val pair = keyPair
        val challenge = pairingChallenge
        if (pair == null || pinInput.length != 6) {
            pairError = "请输入完整的 6 位配对 PIN"
            return
        }
        if (challenge == null || challenge.pairingId != id) {
            pairError = "配对挑战已失效，请重新发送配对请求"
            return
        }
        if (!fingerprintConfirmed) {
            pairError = "请先核对电脑托盘与手机显示的电脑身份指纹"
            return
        }
        if (busy) {
            return
        }
        if (mode == "ble") {
            onNeedBlePermissions()
        }

        scope.launch {
            busy = true
            pairError = null
            status = "正在确认配对…"
            try {
                runWithTransport { client ->
                    val devId = client.pairConfirm(challenge, pinInput)
                    val statusAttempt = runCatching {
                        client.serverStatus(devId).getJSONObject("payload")
                    }
                    val statusPayload = statusAttempt.getOrNull()
                    val at = System.currentTimeMillis()
                    deviceId = devId
                    pairedAt = at
                    val record = PairingRecord(
                        deviceId = devId,
                        deviceName = deviceName.ifBlank { "我的手机" },
                        privateKey = pair.private.encoded,
                        publicKey = pair.public.encoded,
                        pairedAt = at,
                        serverPublicKey = challenge.serverPublicKey,
                        serverFingerprint = challenge.serverFingerprint
                    )
                    withContext(Dispatchers.IO) { pairingStore.save(record) }
                    BandKeyWidgetProvider.refresh(context)
                    pairingId = null
                    pairingChallenge = null
                    fingerprintConfirmed = false
                    pinInput = ""
                    showPairing = false
                    tab = MainTab.UNLOCK
                    if (statusPayload != null) {
                        applyServerStatus(statusPayload)
                    } else if (statusAttempt.exceptionOrNull()?.message.orEmpty().contains("unknown_type")) {
                        applyLegacyServerStatus()
                    } else {
                        status = "配对成功，正在等待电脑状态确认"
                    }
                }
            } catch (e: Exception) {
                val raw = e.message.orEmpty()
                val mapped = pairingError(raw)
                pairError = mapped
                status = mapped
                if (raw.contains("pairing_expired") || raw.contains("unknown_pairing")) {
                    pairingId = null
                    pairingChallenge = null
                    fingerprintConfirmed = false
                } else if (
                    raw.contains("pairing_upgrade_required") ||
                    raw.contains("pairing_server_signature_invalid") ||
                    raw.contains("pairing_fingerprint_invalid")
                ) {
                    pairingId = null
                    pairingChallenge = null
                    fingerprintConfirmed = false
                }
            } finally {
                busy = false
            }
        }
    }

    suspend fun awaitUnlockOutcome(
        client: ProtocolClient,
        requestId: Long,
        ownerDeviceId: String
    ): Pair<String, String?> {
        val deadline = System.currentTimeMillis() + 12_000
        while (System.currentTimeMillis() < deadline) {
            val response = try {
                client.unlockStatus(requestId, ownerDeviceId)
            } catch (e: ProtocolException) {
                if (e.message.orEmpty().contains("unknown_type")) {
                    return "submitted" to null
                }
                throw e
            }

            val payload = response.getJSONObject("payload")
            val state = payload.optString("state", "submitted")
            if (state == "succeeded" || state == "failed") {
                return state to payload.optString("error").takeIf { it.isNotBlank() }
            }
            delay(600)
        }
        return "submitted" to null
    }

    fun unlock(channelLabel: String? = null, nfcKeyHint: String? = null) {
        val pair = keyPair
        val launchDeviceId = deviceId
        if (pair == null || launchDeviceId.isEmpty()) {
            openPairing()
            return
        }
        if (busy) {
            return
        }
        if (mode == "ble") {
            onNeedBlePermissions()
        }

        scope.launch {
            busy = true
            uiError = null
            receipt = null
            receiptNotice = ""
            var requestId = 0L
            var outcomeState = "submitted"
            status = "正在验证签名并请求解锁…"
            try {
                runWithTransport { client ->
                    val result = client.unlock(
                        keyPair = pair,
                        deviceId = launchDeviceId,
                        method = if (nfcKeyHint == null) "phone" else "nfc",
                        keyHint = nfcKeyHint
                    )
                    val payload = result.getJSONObject("payload")
                    val accepted = payload.optBoolean("accepted", payload.optBoolean("ok"))
                    if (!accepted) {
                        throw ProtocolException("unlock_denied: 电脑拒绝了本次解锁请求")
                    }
                    requestId = payload.optLong("requestId", 0L)
                    if (requestId <= 0) {
                        throw ProtocolException("bad_response: 电脑没有返回解锁请求编号")
                    }

                    val (state, error) = awaitUnlockOutcome(client, requestId, launchDeviceId)
                    outcomeState = state
                    if (state == "failed") {
                        throw ProtocolException("unlock_failed:${error ?: "logon_failure"}")
                    }
                }
                val transport = if (activeChannel == "lan") "局域网 TCP" else "蓝牙 LE"
                val channel = channelLabel ?: transport
                receipt = UnlockReceipt(
                    at = System.currentTimeMillis(),
                    target = pcStatus.pcName.ifBlank { targetLabel(serverUrl, mode) },
                    channel = channel,
                    keyHint = nfcKeyHint,
                    state = outcomeState,
                    requestId = requestId
                )
                if (nfcKeyHint != null) {
                    nfcNotice = "NFC 验证成功 · $nfcKeyHint"
                }
                pcStatus = pcStatus.copy(
                    online = true,
                    isLocked = outcomeState != "succeeded",
                    credentialProviderConnected = outcomeState != "succeeded",
                    unlockReady = outcomeState != "succeeded"
                )
                status = if (outcomeState == "succeeded") {
                    "Windows 已确认登录成功"
                } else {
                    "已提交解锁请求，等待 Windows 完成登录"
                }
                if (nfcKeyHint != null && outcomeState != "succeeded") {
                    nfcNotice = "NFC 已提交 · 等待 Windows 登录结果"
                }
            } catch (e: Exception) {
                val raw = e.message.orEmpty()
                pcStatus = when {
                    raw.contains("no_credential") -> pcStatus.copy(credentialSet = false)
                    raw.contains("credential_unreadable") -> pcStatus.copy(credentialSet = false)
                    raw.contains("password_invalid") ||
                        raw.contains("credential_invalid") -> pcStatus.copy(credentialRejected = true)
                    raw.contains("computer_not_locked") ||
                        raw.contains("unlock_not_ready") -> pcStatus.copy(
                        isLocked = false,
                        credentialProviderConnected = false,
                        unlockReady = false
                    )
                    raw.contains("unknown_device") -> pcStatus.copy(paired = false, revoked = true)
                    else -> pcStatus
                }
                uiError = unlockError(raw)
                status = uiError?.title ?: "解锁失败"
            } finally {
                busy = false
                nfcPhase = NfcPhase.IDLE
            }
        }
    }

    fun refreshReceiptOutcome() {
        val current = receipt ?: return
        val requestId = current.requestId ?: return
        val currentDeviceId = deviceId
        if (currentDeviceId.isBlank() || busy) {
            return
        }

        scope.launch {
            busy = true
            receiptNotice = ""
            try {
                runWithTransport { client ->
                    val payload = client.unlockStatus(requestId, currentDeviceId).getJSONObject("payload")
                    if (receipt?.requestId != requestId) {
                        return@runWithTransport
                    }
                    when (val state = payload.optString("state", "unknown")) {
                        "succeeded" -> {
                            receipt = current.copy(state = state)
                            status = "Windows 已确认登录成功"
                            pcStatus = pcStatus.copy(
                                online = true,
                                isLocked = false,
                                credentialProviderConnected = false,
                                unlockReady = false
                            )
                        }
                        "failed" -> {
                            val error = payload.optString("error").ifBlank { "logon_failure" }
                            pcStatus = when (error) {
                                "credential_invalid" -> pcStatus.copy(credentialRejected = true)
                                "credential_unreadable" -> pcStatus.copy(credentialSet = false)
                                "component_not_connected",
                                "component_disconnected",
                                "component_error" -> pcStatus.copy(
                                    credentialProviderConnected = false,
                                    isLocked = false,
                                    unlockReady = false
                                )
                                else -> pcStatus
                            }
                            receipt = null
                            uiError = unlockError("unlock_failed:$error")
                            status = uiError?.title ?: "解锁失败"
                        }
                        "unknown" -> {
                            receiptNotice = "电脑已重启、请求记录不存在，或当前设备与发起设备不一致，请重新发起解锁。"
                        }
                        else -> {
                            receiptNotice = "Windows 尚未返回最终结果，请稍后再次刷新。"
                        }
                    }
                }
            } catch (e: CancellationException) {
                throw e
            } catch (e: Exception) {
                receiptNotice = if (e.message.orEmpty().contains("unknown_type")) {
                    "电脑服务版本过旧，无法查询最终登录结果。"
                } else {
                    "暂时无法查询电脑状态，请检查连接后重试。"
                }
            } finally {
                busy = false
            }
        }
    }

    suspend fun retryPendingRevoke(): Boolean {
        val pending = withContext(Dispatchers.IO) { pairingStore.loadPendingRevoke() } ?: return true
        return try {
            runWithTransport(updateUi = false) { client ->
                client.revoke(
                    RevokeTicket(
                        deviceId = pending.deviceId,
                        nonce = pending.nonce,
                        signature = pending.signature
                    )
                )
            }
            withContext(Dispatchers.IO) { pairingStore.clearPendingRevoke() }
            true
        } catch (e: CancellationException) {
            throw e
        } catch (e: Exception) {
            val raw = e.message.orEmpty()
            if (raw.contains("unknown_device") ||
                raw.contains("bad_signature") ||
                raw.contains("invalid_nonce")
            ) {
                withContext(Dispatchers.IO) { pairingStore.clearPendingRevoke() }
                true
            } else {
                false
            }
        }
    }

    LaunchedEffect(Unit) {
        delay(800)
        while (true) {
            val pending = withContext(Dispatchers.IO) { pairingStore.loadPendingRevoke() }
            if (pending != null && !busy) {
                retryPendingRevoke()
            }
            delay(60_000)
        }
    }

    fun unpair() {
        if (busy) {
            return
        }
        scope.launch {
            busy = true
            val pair = keyPair
            val currentDeviceId = deviceId
            var finalStatus = "已解除本机配对"
            try {
                if (pair != null && currentDeviceId.isNotEmpty()) {
                    val ticket = withContext(Dispatchers.Default) {
                        createRevokeTicket(pair, currentDeviceId)
                    }
                    try {
                        runWithTransport { client -> client.revoke(ticket) }
                        withContext(Dispatchers.IO) { pairingStore.clearPendingRevoke() }
                        finalStatus = "已解除配对并撤销电脑授权"
                    } catch (e: CancellationException) {
                        throw e
                    } catch (e: Exception) {
                        val raw = e.message.orEmpty()
                        if (raw.contains("unknown_device") ||
                            raw.contains("bad_signature") ||
                            raw.contains("invalid_nonce")
                        ) {
                            withContext(Dispatchers.IO) { pairingStore.clearPendingRevoke() }
                            finalStatus = "已解除本机配对，电脑端授权已不存在"
                        } else {
                            withContext(Dispatchers.IO) {
                                pairingStore.savePendingRevoke(
                                    PendingRevoke(
                                        deviceId = ticket.deviceId,
                                        nonce = ticket.nonce,
                                        signature = ticket.signature,
                                        createdAt = System.currentTimeMillis()
                                    )
                                )
                            }
                            finalStatus = if (raw.contains("unknown_type")) {
                                "已解除本机配对；电脑端版本过旧，撤销将在升级后重试"
                            } else {
                                "已解除本机配对；电脑离线，撤销请求已排队"
                            }
                        }
                    }
                }

                withContext(Dispatchers.IO) { pairingStore.clear() }
                BandKeyWidgetProvider.refresh(context)
                keyPair = null
                deviceId = ""
                pairedAt = 0L
                pairingId = null
                pairingChallenge = null
                fingerprintConfirmed = false
                pinInput = ""
                pcStatus = PcStatus()
                activeChannel = null
                pendingUnpair = false
                receipt = null
                uiError = null
                status = finalStatus
            } finally {
                busy = false
            }
        }
    }

    fun selectUnlockChannel(channel: String) {
        if (channel == unlockChannel) {
            if (channel == "nfc") {
                nfcAvailability = nfcAvailabilityProvider()
            }
            return
        }
        nfcScanPurpose = null
        nfcPhase = NfcPhase.IDLE
        onStopNfcReader()
        unlockChannel = channel
        onUnlockChannelChange(channel)
        if (channel == "nfc") {
            nfcAvailability = nfcAvailabilityProvider()
            nfcNotice = if (nfcKeys.isEmpty()) {
                "绑定一张实体卡，作为本机备用钥匙"
            } else {
                "将 NFC 钥匙靠近手机背面"
            }
        }
    }

    fun stopNfcScan(message: String? = null) {
        nfcScanPurpose = null
        nfcOverwriteTarget = null
        nfcPhase = NfcPhase.IDLE
        onStopNfcReader()
        if (message != null) {
            nfcNotice = message
        }
    }

    suspend fun bindNfcTag(tag: Tag, allowOverwrite: Boolean = false) {
        val existing = withContext(Dispatchers.IO) {
            runCatching { NfcCard.readPayload(tag) }.getOrNull()
        }
        val existingHash = existing
            ?.takeIf(NfcCredential::isValid)
            ?.let(NfcCredential::hash)
        val remaining = nfcKeys.filterNot { record ->
            existingHash != null && NfcCredential.hashEquals(record.tokenHash, existingHash)
        }
        if (remaining.size >= NfcKeyStore.MAX_KEYS) {
            nfcPhase = NfcPhase.ERROR
            nfcNotice = "最多绑定 ${NfcKeyStore.MAX_KEYS} 张 NFC 钥匙，请先移除旧钥匙"
            return
        }

        val payload = NfcCredential.newPayload()
        val result = withContext(Dispatchers.IO) {
            runCatching { NfcCard.writePayload(tag, payload, allowOverwrite) }
                .getOrElse { NfcCard.WriteResult.Failed(it.message ?: "NFC 写入失败") }
        }
        when (result) {
            NfcCard.WriteResult.Success -> Unit
            NfcCard.WriteResult.NotWritable -> {
                nfcPhase = NfcPhase.ERROR
                nfcNotice = "这张卡是只读卡，无法写入；请更换可写 NFC 卡"
                return
            }
            is NfcCard.WriteResult.Unsupported -> {
                nfcPhase = NfcPhase.ERROR
                val detected = result.technologies.joinToString(" / ").ifBlank { "未知技术" }
                nfcNotice =
                    "这张卡不支持 NDEF（检测到 $detected）；请使用 NTAG213/215/216 等 NDEF 卡"
                return
            }
            is NfcCard.WriteResult.TooLarge -> {
                nfcPhase = NfcPhase.ERROR
                nfcNotice = "卡片容量不足：需要 ${result.required} 字节，本卡可用 ${result.capacity} 字节"
                return
            }
            is NfcCard.WriteResult.HasForeignData -> {
                nfcOverwriteTarget = NfcOverwriteTarget(tag, result.recordCount)
                nfcPhase = NfcPhase.CONFIRM
                nfcNotice = "卡片已有 ${result.recordCount} 条其他 NDEF 记录，请确认是否覆盖"
                return
            }
            is NfcCard.WriteResult.Failed -> {
                nfcPhase = NfcPhase.ERROR
                nfcNotice =
                    "写卡失败：${result.reason}；请保持卡片贴近手机后重试，若仍失败可能是卡片已加密或锁定"
                return
            }
        }

        val hash = NfcCredential.hash(payload)
        val hint = NfcCredential.hint(hash)
        val now = System.currentTimeMillis()
        val record = NfcKeyRecord(
            id = java.util.UUID.randomUUID().toString(),
            name = "NFC 钥匙 ${remaining.size + 1}",
            tokenHash = hash,
            hint = hint,
            boundAt = now,
            lastUsedAt = 0L
        )
        val updated = (listOf(record) + remaining).take(NfcKeyStore.MAX_KEYS)
        withContext(Dispatchers.IO) { nfcKeyStore.save(updated) }
        BandKeyWidgetProvider.refresh(context)
        nfcKeys = updated
        nfcPhase = NfcPhase.IDLE
        nfcOverwriteTarget = null
        nfcRejectedHint = ""
        nfcNotice = "NFC 钥匙已绑定 · $hint"
    }

    suspend fun readNfcUnlock(tag: Tag) {
        val payload = withContext(Dispatchers.IO) {
            runCatching { NfcCard.readPayload(tag) }.getOrNull()
        }
        // 读取完成后才关闭 Reader Mode；绑定流程则要一直保持到写入结束。
        onStopNfcReader()
        if (payload == null) {
            nfcPhase = NfcPhase.ERROR
            nfcNotice = "没有读取到 NDEF 数据，请重新贴卡"
            return
        }
        if (!NfcCredential.isValid(payload)) {
            nfcPhase = NfcPhase.REJECTED
            nfcRejectedHint = ""
            nfcNotice = "已读取卡片，但其中没有 BandKey 身份令牌"
            return
        }

        val hash = NfcCredential.hash(payload)
        val record = nfcKeys.firstOrNull {
            NfcCredential.hashEquals(it.tokenHash, hash)
        }
        if (record == null) {
            nfcPhase = NfcPhase.REJECTED
            nfcRejectedHint = NfcCredential.hint(hash)
            nfcNotice = "这张卡尚未加入本机授权列表"
            return
        }

        val used = record.copy(lastUsedAt = System.currentTimeMillis())
        val updated = nfcKeys.map { if (it.id == used.id) used else it }
        withContext(Dispatchers.IO) { nfcKeyStore.save(updated) }
        nfcKeys = updated
        nfcRejectedHint = ""
        nfcPhase = NfcPhase.VERIFYING
        nfcNotice = "正在核对 ${used.hint}"
        unlock(channelLabel = "NFC · 本地验签", nfcKeyHint = used.hint)
    }

    fun handleNfcTag(tag: Tag) {
        val purpose = nfcScanPurpose ?: return
        nfcScanPurpose = null
        nfcLastPurpose = purpose
        scope.launch {
            nfcPhase = if (purpose == NfcScanPurpose.BIND) NfcPhase.BINDING else NfcPhase.VERIFYING
            try {
                when (purpose) {
                    NfcScanPurpose.BIND -> bindNfcTag(tag)
                    NfcScanPurpose.UNLOCK -> readNfcUnlock(tag)
                }
            } catch (e: Exception) {
                nfcPhase = NfcPhase.ERROR
                nfcNotice = if (purpose == NfcScanPurpose.BIND) {
                    "写卡失败：${e.message ?: "请保持卡片贴近手机后重试"}"
                } else {
                    "NFC 读取失败：${e.message ?: "请重新贴卡"}"
                }
            } finally {
                // 写卡/读卡期间必须保持 Reader Mode 和 RF 场，完成后才释放。
                onStopNfcReader()
            }
        }
    }

    fun beginNfcScan(purpose: NfcScanPurpose) {
        if (busy) {
            return
        }
        val availability = nfcAvailabilityProvider()
        nfcAvailability = availability
        if (availability != NfcAvailability.READY) {
            nfcScanPurpose = null
            nfcPhase = NfcPhase.IDLE
            nfcNotice = when (availability) {
                NfcAvailability.UNSUPPORTED -> "这台手机没有 NFC 读卡硬件"
                NfcAvailability.DISABLED -> "请先在系统设置中开启 NFC"
                NfcAvailability.READY -> ""
            }
            return
        }

        nfcScanPurpose = purpose
        nfcLastPurpose = purpose
        nfcPhase = NfcPhase.SCANNING
        nfcNotice = if (purpose == NfcScanPurpose.BIND) {
            "请将 NFC 卡贴近手机背面，已有数据会先询问是否覆盖"
        } else {
            "将已绑定的 NFC 钥匙贴近手机背面"
        }
        val started = onStartNfcReader { tag -> handleNfcTag(tag) }
        if (started != NfcAvailability.READY) {
            nfcAvailability = started
            nfcScanPurpose = null
            nfcPhase = NfcPhase.IDLE
            onStopNfcReader()
            nfcNotice = when (started) {
                NfcAvailability.UNSUPPORTED -> "这台手机没有 NFC 读卡硬件"
                NfcAvailability.DISABLED -> "请先在系统设置中开启 NFC"
                NfcAvailability.READY -> ""
            }
        }
    }

    fun bindNfcKey() {
        beginNfcScan(NfcScanPurpose.BIND)
    }

    fun confirmNfcOverwrite() {
        val target = nfcOverwriteTarget ?: return
        nfcOverwriteTarget = null
        nfcPhase = NfcPhase.BINDING
        scope.launch {
            try {
                bindNfcTag(target.tag, allowOverwrite = true)
            } catch (e: Exception) {
                nfcPhase = NfcPhase.ERROR
                nfcNotice = "覆盖绑定失败：${e.message ?: "请重新贴卡"}"
            }
        }
    }

    fun cancelNfcOverwrite() {
        nfcOverwriteTarget = null
        nfcPhase = NfcPhase.IDLE
        nfcNotice = "已取消绑定，卡片内容未被修改"
    }

    fun openNfcBinding() {
        tab = MainTab.UNLOCK
        if (unlockChannel != "nfc") {
            selectUnlockChannel("nfc")
        }
        bindNfcKey()
    }

    fun scanNfcUnlock() {
        if (nfcKeys.isEmpty()) {
            bindNfcKey()
            return
        }
        if (deviceId.isEmpty() || keyPair == null) {
            openPairing()
            return
        }
        beginNfcScan(NfcScanPurpose.UNLOCK)
    }

    fun renameNfcKey(record: NfcKeyRecord, name: String) {
        val safe = name.trim().take(32)
        if (safe.isEmpty()) {
            nfcNotice = "钥匙名称不能为空"
            return
        }
        scope.launch {
            val updated = nfcKeys.map { if (it.id == record.id) it.copy(name = safe) else it }
            withContext(Dispatchers.IO) { nfcKeyStore.save(updated) }
            nfcKeys = updated
            nfcRenameTarget = null
            nfcNotice = "钥匙已重命名为 $safe"
        }
    }

    fun deleteNfcKey(record: NfcKeyRecord) {
        if (nfcPhase == NfcPhase.SCANNING) {
            stopNfcScan()
        }
        scope.launch {
            val updated = nfcKeys.filterNot { it.id == record.id }
            withContext(Dispatchers.IO) { nfcKeyStore.save(updated) }
            BandKeyWidgetProvider.refresh(context)
            nfcKeys = updated
            nfcDeleteTarget = null
            nfcPhase = NfcPhase.IDLE
            nfcRejectedHint = ""
            nfcNotice = if (updated.isEmpty()) {
                "已移除全部 NFC 钥匙，可随时重新绑定"
            } else {
                "已移除 ${record.hint}"
            }
        }
    }

    val paired = deviceId.isNotEmpty() && keyPair != null
    val channelReady = mode == "ble" || serverUrl.isNotBlank()

    BkBackground {
        Box(Modifier.fillMaxSize()) {
            Column(
                modifier = Modifier
                    .fillMaxSize()
                    .statusBarsPadding()
            ) {
                AnimatedContent(
                    targetState = tab,
                    modifier = Modifier
                        .weight(1f)
                        .fillMaxWidth(),
                    transitionSpec = {
                        (
                            fadeIn(tween(220)) +
                                slideInVertically(
                                    animationSpec = tween(220),
                                    initialOffsetY = { it / 22 }
                                )
                            ).togetherWith(fadeOut(tween(140)))
                    },
                    label = "main-tab"
                ) { current ->
                    when (current) {
                        MainTab.UNLOCK -> UnlockHome(
                            mode = mode,
                            activeChannel = activeChannel,
                            paired = paired,
                            pcStatus = pcStatus,
                            credentialReady = credentialReady,
                            busy = busy,
                            status = status,
                            lastReceipt = receipt,
                            nfcMode = unlockChannel == "nfc",
                            nfcAvailability = nfcAvailability,
                            nfcKeys = nfcKeys,
                            nfcPhase = nfcPhase,
                            nfcNotice = nfcNotice,
                            nfcRejectedHint = nfcRejectedHint,
                            nfcLastPurpose = nfcLastPurpose,
                            onChannelChange = { selectUnlockChannel(it) },
                            onBindNfc = { bindNfcKey() },
                            onScanNfc = { scanNfcUnlock() },
                            onCancelNfc = { stopNfcScan("已取消 NFC 扫描") },
                            onOpenNfcSettings = onOpenNfcSettings,
                            onRefreshNfc = {
                                nfcAvailability = nfcAvailabilityProvider()
                                nfcNotice = when (nfcAvailability) {
                                    NfcAvailability.READY -> "NFC 已可用，可以继续贴卡"
                                    NfcAvailability.DISABLED -> "NFC 仍处于关闭状态"
                                    NfcAvailability.UNSUPPORTED -> "这台手机没有 NFC 读卡硬件"
                                }
                            },
                            onUnlock = { unlock() },
                            onPair = { openPairing() },
                            onOpenSettings = { tab = MainTab.SETTINGS }
                        )
                        MainTab.DEVICES -> DevicesScreen(
                            deviceName = deviceName,
                            deviceId = deviceId,
                            pairedAt = pairedAt,
                            busy = busy,
                            nfcAvailability = nfcAvailability,
                            nfcKeys = nfcKeys,
                            onPair = { openPairing() },
                            onRequestUnpair = { pendingUnpair = true },
                            onBindNfc = { openNfcBinding() },
                            onRenameNfc = { record ->
                                nfcRenameTarget = record
                                nfcRenameValue = record.name
                            },
                            onDeleteNfc = { record -> nfcDeleteTarget = record }
                        )
                        MainTab.SETTINGS -> SettingsScreen(
                            theme = theme,
                            onThemeChange = { value ->
                                theme = value
                                onThemeChange(value)
                            },
                            mode = mode,
                            serverUrl = serverUrl,
                            deviceName = deviceName,
                            deviceId = deviceId,
                            pcStatus = pcStatus,
                            credentialReady = credentialReady,
                            busy = busy,
                            status = status,
                            nfcKeysCount = nfcKeys.size,
                            nfcAvailability = nfcAvailability,
                            nfcAutoUnlock = nfcAutoUnlock,
                            updateCheck = updateCheck,
                            onUpdateCheckChange = { updateCheck = it },
                            onModeChange = { value ->
                                mode = value
                                onModeChange(value)
                                if (value == "ble") {
                                    onNeedBlePermissions()
                                }
                            },
                            onUrlChange = { value ->
                                serverUrl = value
                                onUrlChange(value)
                            },
                            onDeviceNameChange = { value ->
                                val safe = value.take(64)
                                deviceName = safe
                                onDeviceNameChange(safe)
                            },
                            onNfcAutoUnlockChange = { enabled ->
                                nfcAutoUnlock = enabled
                                onNfcAutoUnlockChange(enabled)
                            },
                            onOpenDevices = { tab = MainTab.DEVICES },
                            onOpenNfcSettings = onOpenNfcSettings,
                            onRequestUnpair = { pendingUnpair = true }
                        )
                    }
                }

                if (!showPairing && uiError == null && receipt == null) {
                    BottomNav(
                        selected = tab,
                        onSelect = { tab = it },
                        modifier = Modifier
                            .fillMaxWidth()
                            .padding(horizontal = 20.dp, vertical = 10.dp)
                            .navigationBarsPadding()
                    )
                }
            }

            AnimatedVisibility(
                visible = showPairing,
                enter = slideInVertically(
                    animationSpec = tween(280),
                    initialOffsetY = { it }
                ) + fadeIn(tween(180)),
                exit = slideOutVertically(
                    animationSpec = tween(220),
                    targetOffsetY = { it }
                ) + fadeOut(tween(140)),
                modifier = Modifier.fillMaxSize()
            ) {
                PairingOverlay(
                    deviceName = deviceName,
                    mode = mode,
                    activeChannel = activeChannel,
                    pairingId = pairingId,
                    serverFingerprint = pairingChallenge?.serverFingerprint,
                    fingerprintConfirmed = fingerprintConfirmed,
                    pinInput = pinInput,
                    pairError = pairError,
                    remainingSeconds = pairingRemaining,
                    busy = busy,
                    status = status,
                    onFingerprintConfirmedChange = { fingerprintConfirmed = it },
                    onPinChange = { pinInput = it },
                    onConfirm = { confirmPairing() },
                    onResend = { startPairing() },
                    onClose = { closePairing() }
                )
            }

            AnimatedVisibility(
                visible = uiError != null,
                enter = fadeIn(tween(220)),
                exit = fadeOut(tween(140)),
                modifier = Modifier.fillMaxSize()
            ) {
                uiError?.let { error ->
                    ErrorOverlay(
                        error = error,
                        onRetry = {
                            uiError = null
                            if (keyPair == null || deviceId.isEmpty()) {
                                openPairing()
                            } else {
                                unlock()
                            }
                        },
                        onDismiss = {
                            uiError = null
                            status = "已返回解锁主页"
                        }
                    )
                }
            }

            AnimatedVisibility(
                visible = receipt != null,
                enter = fadeIn(tween(260)),
                exit = fadeOut(tween(160)),
                modifier = Modifier.fillMaxSize()
            ) {
                receipt?.let { value ->
                    if (value.state == "succeeded") {
                        SuccessOverlay(
                            receipt = value,
                            onDone = { receipt = null }
                        )
                    } else {
                        SubmittedOverlay(
                            receipt = value,
                            busy = busy,
                            notice = receiptNotice,
                            onRefresh = { refreshReceiptOutcome() },
                            onDone = {
                                receipt = null
                                receiptNotice = ""
                            }
                        )
                    }
                }
            }

            if (pendingUnpair) {
                ConfirmUnpairOverlay(
                    busy = busy,
                    onCancel = { pendingUnpair = false },
                    onConfirm = { unpair() }
                )
            }

            nfcRenameTarget?.let { record ->
                NfcKeyNameOverlay(
                    value = nfcRenameValue,
                    onValueChange = { nfcRenameValue = it.take(32) },
                    onCancel = { nfcRenameTarget = null },
                    onConfirm = { renameNfcKey(record, nfcRenameValue) }
                )
            }

            nfcDeleteTarget?.let { record ->
                NfcKeyDeleteOverlay(
                    record = record,
                    onCancel = { nfcDeleteTarget = null },
                    onConfirm = { deleteNfcKey(record) }
                )
            }

            nfcOverwriteTarget?.let { target ->
                NfcOverwriteOverlay(
                    recordCount = target.recordCount,
                    onCancel = { cancelNfcOverwrite() },
                    onConfirm = { confirmNfcOverwrite() }
                )
            }
        }
    }
}
