package com.wdtt.plus

import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.asStateFlow
import org.json.JSONObject
import java.security.SecureRandom

private const val CLIENT_TRANSFER_FORMAT = "wdtt-plus-client"
private const val CLIENT_TRANSFER_VERSION = 1

data class ClientTransferPayload(
    val password: String,
    val label: String,
    val vkHash: String,
    val expiresAt: Long,
    val deactivated: Boolean,
    val createdAt: Long = System.currentTimeMillis(),
    val limits: ServerClientLimits = ServerClientLimits()
)

object ClientPasswordRules {
    const val LENGTH = 16
    const val ALPHABET = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghjkmnpqrstuvwxyz23456789"
    private val random = SecureRandom()

    fun generate(): String = buildString(LENGTH) {
        repeat(LENGTH) { append(ALPHABET[random.nextInt(ALPHABET.length)]) }
    }

    fun validate(value: String): String? = when {
        value.length != LENGTH -> "Пароль должен содержать ровно $LENGTH символов."
        value.any { it !in ALPHABET } -> "Допустимы только безопасные латинские буквы и цифры без 0, 1, I, i, O, o и l."
        else -> null
    }
}

object ClientTransferCodec {
    fun encode(payload: ClientTransferPayload): String {
        ClientPasswordRules.validate(payload.password)?.let { throw IllegalArgumentException(it) }
        require(payload.expiresAt >= 0) { "Некорректный срок клиента." }
        require(payload.label.length <= 40 && payload.label.none(Char::isISOControl)) { "Название клиента повреждено или слишком длинное." }
        validateLimits(payload.limits)
        val vkHash = normalizeVkHashes(payload.vkHash)
        return JSONObject()
            .put("format", CLIENT_TRANSFER_FORMAT)
            .put("version", if (payload.limits.directionalState) 3 else if (payload.limits.restricted || payload.limits.usedBytes > 0 || payload.limits.quotaHeld) 2 else CLIENT_TRANSFER_VERSION)
            .put("created_at", payload.createdAt)
            .put("password", payload.password)
            .put("label", payload.label.trim())
            .put("vk_hash", vkHash)
            .put("expires_at", payload.expiresAt)
            .put("deactivated", payload.deactivated)
            .apply { if (payload.limits.restricted || payload.limits.usedBytes > 0 || payload.limits.quotaHeld) put("limits", JSONObject().put("quota_bytes", payload.limits.quotaBytes).put("download_kbps", payload.limits.downloadKbps).put("upload_kbps", payload.limits.uploadKbps).put("used_bytes", payload.limits.usedBytes).put("quota_held", payload.limits.quotaHeld).put("quota_mode", payload.limits.quotaMode).put("download_quota_bytes", payload.limits.downloadQuotaBytes).put("upload_quota_bytes", payload.limits.uploadQuotaBytes).put("download_used_bytes", payload.limits.downloadUsedBytes).put("upload_used_bytes", payload.limits.uploadUsedBytes)) }
            .toString()
    }

    fun decode(value: String): ClientTransferPayload {
        val json = runCatching { JSONObject(value.trim()) }
            .getOrElse { throw IllegalArgumentException("Данные клиента повреждены или имеют неверный формат.") }
        require(json.optString("format") == CLIENT_TRANSFER_FORMAT) { "Это не файл переноса клиента TARVIS." }
        require(json.optInt("version", -1) in 1..3) { "Версия файла клиента не поддерживается." }
        if (json.optInt("version") >= 2) require(json.optJSONObject("limits") != null) { "В файле отсутствуют ограничения клиента." }
        val limitsJson = json.optJSONObject("limits")
        require(!json.has("limits") || limitsJson != null) { "Ограничения клиента повреждены." }
        limitsJson?.let { limits ->
            listOf("quota_bytes", "used_bytes", "download_kbps", "upload_kbps").forEach { key ->
                val field = limits.opt(key)
                require(field is Int || field is Long) { "Ограничения клиента повреждены." }
            }
            listOf("download_quota_bytes", "upload_quota_bytes", "download_used_bytes", "upload_used_bytes").forEach { key -> require(!limits.has(key) || limits.opt(key) is Int || limits.opt(key) is Long) { "Направленные ограничения повреждены." } }
            require(!limits.has("quota_mode") || limits.opt("quota_mode") is String) { "Режим квоты повреждён." }
            require(!limits.has("quota_held") || limits.opt("quota_held") is Boolean) { "Ограничения клиента повреждены." }
        }
        val limits = parseServerClientLimits(limitsJson)
        validateLimits(limits)
        require(!limits.directionalState || json.optInt("version") >= 3) { "Направленные квоты требуют версию переноса 3." }
        val password = json.optString("password")
        ClientPasswordRules.validate(password)?.let { throw IllegalArgumentException(it) }
        val label = json.optString("label").trim()
        require(label.length <= 40 && label.none(Char::isISOControl)) { "Название клиента повреждено или длиннее 40 символов." }
        val vkHash = normalizeVkHashes(json.optString("vk_hash"))
        val expiresAt = json.optLong("expires_at", -1)
        require(expiresAt >= 0) { "В файле указан некорректный срок клиента." }
        return ClientTransferPayload(
            password = password,
            label = label,
            vkHash = vkHash,
            expiresAt = expiresAt,
            deactivated = json.optBoolean("deactivated", false),
            createdAt = json.optLong("created_at", 0),
            limits = limits
        )
    }

    fun isClientTransfer(value: String): Boolean = runCatching {
        val json = JSONObject(value.trim())
        json.optString("format") == CLIENT_TRANSFER_FORMAT
    }.getOrDefault(false)

    fun fromClient(client: ServerClientInfo): ClientTransferPayload = ClientTransferPayload(
        password = client.password,
        label = client.label,
        vkHash = client.vkHash,
        expiresAt = client.expiresAt,
        deactivated = client.status == "deactivated",
        limits = client.limits
    )

    private fun validateLimits(limits: ServerClientLimits) {
        require(limits.quotaBytes in 0..1_000_000_000_000_000 &&
            limits.usedBytes in 0..(Long.MAX_VALUE / 4) && limits.quotaMode in listOf("total", "split") &&
            limits.downloadQuotaBytes in 0..1_000_000_000_000_000 && limits.uploadQuotaBytes in 0..1_000_000_000_000_000 &&
            limits.downloadUsedBytes in 0..limits.usedBytes && limits.uploadUsedBytes in 0..(limits.usedBytes-limits.downloadUsedBytes) &&
            limits.downloadKbps in 0..10_000_000 && limits.uploadKbps in 0..10_000_000
        ) { "Ограничения клиента повреждены." }
    }

    private fun normalizeVkHashes(value: String): String {
        val clean = value.trim()
        if (clean.isBlank()) return ""
        require(clean.length <= 4096 && clean.none(Char::isISOControl)) { "Поле VK-хешей повреждено." }
        val hashes = VkJoinLink.normalizeHashes(clean)
        require(hashes != null) {
            "VK-хеши в переносе имеют неверный формат."
        }
        return hashes
    }
}

object ClientTransferInbox {
    private val mutablePending = MutableStateFlow<String?>(null)
    val pending = mutablePending.asStateFlow()

    fun offer(value: String) {
        mutablePending.value = value.trim()
    }

    fun clear(value: String) {
        if (mutablePending.value == value) mutablePending.value = null
    }
}
