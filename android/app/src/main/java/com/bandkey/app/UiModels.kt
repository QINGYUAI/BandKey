package com.bandkey.app

import android.nfc.Tag

internal data class RecoveryStep(
    val title: String,
    val detail: String
)

internal data class UiError(
    val title: String,
    val message: String,
    val steps: List<RecoveryStep>,
    val code: String
)

internal enum class NfcAvailability {
    READY,
    DISABLED,
    UNSUPPORTED
}

internal enum class NfcPhase {
    IDLE,
    SCANNING,
    BINDING,
    CONFIRM,
    VERIFYING,
    REJECTED,
    ERROR
}

internal enum class NfcScanPurpose {
    BIND,
    UNLOCK
}

internal data class UnlockReceipt(
    val at: Long,
    val target: String,
    val channel: String,
    val keyHint: String? = null,
    val state: String = "succeeded",
    val requestId: Long? = null
)

internal data class PcStatus(
    val online: Boolean = false,
    val checked: Boolean = false,
    val paired: Boolean = false,
    val revoked: Boolean = false,
    val credentialSet: Boolean = false,
    val credentialRejected: Boolean = false,
    val credentialProviderConnected: Boolean = false,
    val isLocked: Boolean = false,
    val unlockReady: Boolean = false,
    val pcName: String = "",
    val serverVersion: String = "",
    val protocolVersion: Int = 1
)

internal data class NfcOverwriteTarget(
    val tag: Tag,
    val recordCount: Int
)
