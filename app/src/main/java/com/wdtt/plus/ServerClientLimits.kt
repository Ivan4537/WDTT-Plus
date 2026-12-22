package com.wdtt.plus

import java.math.BigDecimal
import org.json.JSONObject

/** Administrator-only state; never exported as connection/profile data. */
data class ServerClientLimits(
    val quotaBytes: Long = 0,
    val quotaMode: String = "total",
    val downloadQuotaBytes: Long = 0,
    val uploadQuotaBytes: Long = 0,
    val downloadUsedBytes: Long = 0,
    val uploadUsedBytes: Long = 0,
    val version: Int = 0,
    val downloadKbps: Long = 0,
    val uploadKbps: Long = 0,
    val usedBytes: Long = 0,
    val quotaHeld: Boolean = false,
    val revision: Long = 0,
    val events: List<ServerClientLimitEvent> = emptyList(),
) {
    val split: Boolean get() = quotaMode == "split"
    val directionalState: Boolean get() = split || downloadQuotaBytes > 0 || uploadQuotaBytes > 0 || downloadUsedBytes > 0 || uploadUsedBytes > 0
    val unattributed: Long get() = usedBytes - downloadUsedBytes - uploadUsedBytes
    val exhausted: Boolean get() = if (split) (downloadQuotaBytes > 0 && downloadUsedBytes + unattributed >= downloadQuotaBytes) || (uploadQuotaBytes > 0 && uploadUsedBytes + unattributed >= uploadQuotaBytes) else quotaBytes > 0 && usedBytes >= quotaBytes
    val restricted: Boolean get() = directionalState || quotaBytes > 0 || downloadKbps > 0 || uploadKbps > 0
    val hasActiveRestrictions: Boolean
        get() = (if (split) downloadQuotaBytes > 0 || uploadQuotaBytes > 0 else quotaBytes > 0) ||
            downloadKbps > 0 || uploadKbps > 0
    fun args(): List<String> = listOf(
        "--quota-bytes", quotaBytes.toString(),
        "--download-kbps", downloadKbps.toString(),
        "--upload-kbps", uploadKbps.toString(),
    ) + if (version >= 2 || directionalState) listOf("--quota-mode", quotaMode, "--download-quota-bytes", downloadQuotaBytes.toString(), "--upload-quota-bytes", uploadQuotaBytes.toString()) else emptyList()
    fun usageArgs(): List<String> = listOf("--quota-used-bytes", usedBytes.toString()) + if (directionalState) listOf("--download-used-bytes", downloadUsedBytes.toString(), "--upload-used-bytes", uploadUsedBytes.toString()) else emptyList()
    fun summary(): String = if (split) "Квота приёма: ${volume(downloadQuotaBytes)} · отдачи: ${volume(uploadQuotaBytes)} · ↓ ${limitSpeed(downloadKbps)} · ↑ ${limitSpeed(uploadKbps)}" else "Трафик: ${if (quotaBytes == 0L) "без ограничений" else "${limitNumber(quotaBytes, 1_000_000_000)} ГБ"}" +
        " · ↓ ${limitSpeed(downloadKbps)} · ↑ ${limitSpeed(uploadKbps)}"
}

data class ServerClientLimitEvent(val at: Long, val level: String, val code: String) {
    val description: String get() = when {
        code.startsWith("download_quota_") -> "Приём: " + copy(code = code.removePrefix("download_")).description
        code.startsWith("upload_quota_") -> "Отдача: " + copy(code = code.removePrefix("upload_")).description
        else -> when (code) {
        "limits_updated" -> "Ограничения изменены"
        "quota_reset" -> "Начат новый отсчёт квоты"
        "quota_exhausted" -> "Квота исчерпана; передача остановлена"
        "quota_available" -> "Квота снова доступна"
        "quota_near_limit" -> "Израсходовано 90% квоты"
        "quota_held" -> "Передача приостановлена на время переноса"
        "quota_resumed" -> "Передача после переноса разрешена"
        "quota_recovered" -> "Расход восстановлен после остановки сервера; неиспользованный резерв до 1 МиБ на направление учтён в квоте"
        "quota_storage_failed" -> "Не удалось сохранить расход; передача приостановлена"
        "quota_storage_recovered" -> "Сохранение расхода восстановлено; передача разрешена"
        else -> "Событие управления ограничениями"
        }
    }
}

internal fun parseServerClientLimits(json: JSONObject?): ServerClientLimits = ServerClientLimits(
    quotaBytes = json?.optLong("quota_bytes") ?: 0,
    quotaMode = json?.optString("quota_mode", "total")?.ifEmpty { "total" } ?: "total",
    downloadQuotaBytes = json?.optLong("download_quota_bytes") ?: 0,
    uploadQuotaBytes = json?.optLong("upload_quota_bytes") ?: 0,
    downloadUsedBytes = json?.optLong("download_used_bytes") ?: 0,
    uploadUsedBytes = json?.optLong("upload_used_bytes") ?: 0,
    version = json?.optInt("version") ?: 0,
    downloadKbps = json?.optLong("download_kbps") ?: 0,
    uploadKbps = json?.optLong("upload_kbps") ?: 0,
    usedBytes = json?.optLong("used_bytes") ?: 0,
    quotaHeld = json?.optBoolean("quota_held") ?: false,
    revision = json?.optLong("revision") ?: 0,
    events = buildList {
        val raw = json?.optJSONArray("events") ?: return@buildList
        for (i in 0 until raw.length()) raw.optJSONObject(i)?.let {
            add(ServerClientLimitEvent(it.optLong("at"), it.optString("level"), it.optString("code")))
        }
    },
)

internal fun limitNumber(value: Long, divisor: Long): String =
    BigDecimal.valueOf(value).divide(BigDecimal.valueOf(divisor)).stripTrailingZeros().toPlainString()

internal fun limitSpeed(kbps: Long): String = if (kbps == 0L) "без ограничений" else "${limitNumber(kbps, 1000)} Мбит/с"

internal fun parseLimitValue(text: String, multiplier: Long, maximum: Long): Long? = try {
    if (!Regex("[0-9]+([.,][0-9]+)?").matches(text.trim())) null
    else BigDecimal(text.trim().replace(',', '.')).multiply(BigDecimal.valueOf(multiplier))
        .longValueExact().takeIf { it in 0..maximum }
} catch (_: ArithmeticException) { null } catch (_: NumberFormatException) { null }

internal fun volume(n: Long): String = if (n == 0L) "без ограничений" else "${limitNumber(n, 1_000_000_000)} ГБ"
