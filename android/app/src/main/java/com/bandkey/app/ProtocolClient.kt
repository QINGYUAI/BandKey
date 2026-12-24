package com.bandkey.app

import java.io.Closeable
import java.security.KeyPair
import java.security.interfaces.ECPublicKey
import java.util.UUID
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withTimeout
import org.json.JSONObject

class ProtocolException(message: String) : Exception(message)

data class RevokeTicket(
    val deviceId: String,
    val nonce: String,
    val signature: String
)

data class PairingChallenge(
    val pairingId: String,
    val serverPublicKey: String,
    val serverFingerprint: String,
    val serverSignature: String,
    val clientNonce: String
)

fun createRevokeTicket(keyPair: KeyPair, deviceId: String): RevokeTicket {
    val nonce = UUID.randomUUID().toString().replace("-", "")
    val data = "revoke:$deviceId:$nonce".toByteArray(Charsets.UTF_8)
    return RevokeTicket(
        deviceId = deviceId,
        nonce = nonce,
        signature = Crypto.signUnlockBase64(keyPair, data)
    )
}

class ProtocolClient(private val transport: Transport) : Closeable {

    private class PendingRequest(
        val expectedType: String,
        val deferred: CompletableDeferred<JSONObject>
    )

    private val requestMutex = Mutex()
    private val pendingLock = Any()
    private var pending: PendingRequest? = null

    @Volatile
    private var opened = false

    init {
        transport.setListener { text -> dispatch(text) }
    }

    private fun dispatch(text: String) {
        val obj = try {
            JSONObject(text)
        } catch (_: Exception) {
            return
        }

        val type = obj.optString("type")
        if (type == "error") {
            val payload = obj.optJSONObject("payload")
            val code = payload?.optString("code") ?: "error"
            val message = payload?.optString("message") ?: "服务返回错误"
            val error = ProtocolException("$code: $message")
            takePending()?.deferred?.completeExceptionally(error)
            return
        }

        val request = synchronized(pendingLock) {
            if (pending?.expectedType == type) pending.also { pending = null } else null
        }
        request?.deferred?.complete(obj)
    }

    private fun takePending(): PendingRequest? = synchronized(pendingLock) {
        pending.also { pending = null }
    }

    private suspend fun ensureOpen() {
        if (!opened) {
            transport.open()
            opened = true
        }
    }

    suspend fun request(expectedResponseType: String, type: String, payload: JSONObject): JSONObject {
        return requestMutex.withLock {
            ensureOpen()

            val deferred = CompletableDeferred<JSONObject>()
            synchronized(pendingLock) {
                pending = PendingRequest(expectedResponseType, deferred)
            }

            val message = JSONObject().put("type", type).put("payload", payload)
            try {
                transport.send(message.toString())
                withTimeout(20_000) { deferred.await() }
            } catch (e: ProtocolException) {
                throw e
            } catch (e: Exception) {
                resetConnection()
                throw e
            } finally {
                synchronized(pendingLock) {
                    if (pending?.deferred === deferred) {
                        pending = null
                    }
                }
            }
        }
    }

    private fun resetConnection() {
        opened = false
        runCatching { transport.close() }
    }

    suspend fun pairChallenge(
        keyPair: KeyPair,
        deviceName: String,
        installId: String? = null
    ): PairingChallenge {
        val publicKey = Crypto.publicKeySpkiBase64(keyPair.public as ECPublicKey)
        val clientNonce = UUID.randomUUID().toString().replace("-", "")
        val payload = JSONObject()
            .put("deviceName", deviceName)
            .put("devicePublicKey", publicKey)
            .put("clientNonce", clientNonce)
        if (!installId.isNullOrBlank()) {
            payload.put("installId", installId)
        }
        val response = request(
            "pair_challenge", "pair_request",
            payload
        )
        val challenge = response.getJSONObject("payload")
        val pairingId = requiredPairingField(challenge, "pairingId")
        val serverPublicKey = requiredPairingField(challenge, "serverPublicKey")
        val serverFingerprint = requiredPairingField(challenge, "serverFingerprint")
        val serverSignature = requiredPairingField(challenge, "serverSignature")

        val actualFingerprint = Crypto.serverFingerprint(serverPublicKey)
        if (!actualFingerprint.equals(serverFingerprint, ignoreCase = false)) {
            throw ProtocolException("pairing_fingerprint_invalid: 电脑身份指纹不一致")
        }

        val transcript = pairingTranscript(
            "bandkey-pair-challenge-v1",
            pairingId,
            clientNonce,
            publicKey,
            serverPublicKey
        )
        if (!Crypto.verifyServerSignatureBase64(
                serverPublicKey,
                transcript.toByteArray(Charsets.UTF_8),
                serverSignature
            )
        ) {
            throw ProtocolException("pairing_server_signature_invalid: 电脑身份签名无效")
        }

        return PairingChallenge(
            pairingId = pairingId,
            serverPublicKey = serverPublicKey,
            serverFingerprint = serverFingerprint,
            serverSignature = serverSignature,
            clientNonce = clientNonce
        )
    }

    suspend fun pairConfirm(challenge: PairingChallenge, pin: String): String {
        val success = request(
            "pair_success", "pair_confirm",
            JSONObject().put("pairingId", challenge.pairingId).put("pin", pin)
        )
        val payload = success.getJSONObject("payload")
        val deviceId = requiredPairingField(payload, "deviceId")
        val serverSignature = requiredPairingField(payload, "serverSignature")
        val transcript = pairingTranscript(
            "bandkey-pair-success-v1",
            challenge.pairingId,
            challenge.clientNonce,
            deviceId
        )
        if (!Crypto.verifyServerSignatureBase64(
                challenge.serverPublicKey,
                transcript.toByteArray(Charsets.UTF_8),
                serverSignature
            )
        ) {
            throw ProtocolException("pairing_server_signature_invalid: 配对成功响应签名无效")
        }
        return deviceId
    }

    suspend fun serverStatus(deviceId: String?): JSONObject {
        val payload = JSONObject()
        if (!deviceId.isNullOrBlank()) {
            payload.put("deviceId", deviceId)
        }
        return request("status_result", "status", payload)
    }

    suspend fun revoke(ticket: RevokeTicket): JSONObject {
        return request(
            "device_revoke_result",
            "device_revoke",
            JSONObject()
                .put("deviceId", ticket.deviceId)
                .put("nonce", ticket.nonce)
                .put("signature", ticket.signature)
        )
    }

    suspend fun unlockStatus(requestId: Long, deviceId: String): JSONObject {
        return request(
            "unlock_status_result",
            "unlock_status",
            JSONObject()
                .put("requestId", requestId)
                .put("deviceId", deviceId)
        )
    }

    suspend fun unlock(
        keyPair: KeyPair,
        deviceId: String,
        method: String = "phone",
        keyHint: String? = null
    ): JSONObject {
        val nonce = UUID.randomUUID().toString().replace("-", "")
        val timestamp = System.currentTimeMillis() / 1000
        val data = "unlock:$deviceId:$nonce:$timestamp".toByteArray(Charsets.UTF_8)
        val signature = Crypto.signUnlockBase64(keyPair, data)
        val payload = JSONObject()
            .put("deviceId", deviceId)
            .put("nonce", nonce)
            .put("timestamp", timestamp)
            .put("signature", signature)
            .put("method", method)
        if (!keyHint.isNullOrBlank()) {
            payload.put("keyHint", keyHint)
        }
        return request(
            "unlock_result", "unlock",
            payload
        )
    }

    override fun close() {
        opened = false
        takePending()?.deferred?.completeExceptionally(ProtocolException("连接已关闭"))
        transport.close()
    }

    private fun pairingTranscript(vararg fields: String): String =
        fields.joinToString("\n") { it.trim() }

    private fun requiredPairingField(payload: JSONObject, name: String): String {
        val value = payload.optString(name).trim()
        if (value.isEmpty()) {
            throw ProtocolException("pairing_upgrade_required: 电脑端协议过旧，请升级后重试")
        }
        return value
    }
}
