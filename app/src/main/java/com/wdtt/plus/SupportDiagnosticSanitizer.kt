package com.wdtt.plus

import java.net.URI

internal fun sanitizeSupportDiagnosticText(value: String): String =
    redactSupportText(value).replace(Regex("[\\r\\n]+"), " ").take(700)

// Keep report structure and all rows; the per-event limit must not truncate a report.
internal fun sanitizeSupportReportText(value: String): String = redactSupportText(value)

internal fun supportJournalForReport(entries: List<LogEntry>, loggingEnabled: Boolean): String {
    val state = "Запись журнала: ${if (loggingEnabled) "включена" else "выключена"}."
    if (entries.isEmpty()) return "$state Доступных записей нет: журнал мог быть очищен или процесс перезапущен. Отсутствие записей не исключает сбой."
    // Redact the complete text before bounding it: cutting a key block or a URL
    // first could leave an unrecognisable fragment of a secret in the export.
    val text = sanitizeSupportReportText(entries.joinToString("\n") { entry ->
        "[${entry.severity.name}] ${entry.message}${if (entry.count > 1) " (×${entry.count})" else ""}"
    })
    val limit = 32_000
    val excerpt = text.take(limit)
    val bounded = if (text.length <= limit) text else
        excerpt.substringBeforeLast('\n', excerpt) + "\n[Журнал сокращён по размеру]"
    return "$state Групп записей: ${entries.size}. Повторы объединены; порядок строк не является хронологией.\n$bounded"
}

private fun redactSupportText(value: String): String {
    var text = value.replace(Regex("(?s)-----BEGIN [^-]+-----.*?(?:-----END [^-]+-----|$)"), "<ключ скрыт>")
    text = text.replace(Regex("(?i)https?://[^\\s|\"'<>]+")) { match ->
        runCatching { URI(match.value).host }.getOrNull()?.let { "https://$it/<путь скрыт>" }
            ?: "<URL скрыт>"
    }
    text = text.replace(Regex("(?i)wdtt://[^\\s|\"'<>]+"), "<ссылка скрыта>")
    text = text.replace(Regex("(?i)(\\b(?:access_token|refresh_token|token|password|connectionPassword|credential|secret|privatekey|vkHashes|wdtt_hash|hash|пароль|хеш)[\"']?\\s*[:=]\\s*)(\"[^\"]*\"|'[^']*'|[^\\s,;|]+)"), "$1<скрыто>")
    text = text.replace(Regex("(?i)\\bBearer\\s+\\S+"), "Bearer <скрыто>")
    text = text.replace(Regex("(?i)(\\b[A-Za-z0-9_]*(?:password|credential|secret|token|private_key|login|config_b64)[A-Za-z0-9_]*\\s*[:=]\\s*)([^\\s;|]+)"), "$1<скрыто>")
    text = text.replace(Regex("(?<![A-Za-z0-9+/])[A-Za-z0-9+/]{43}=(?![A-Za-z0-9+/=])"), "<ключ скрыт>")
    text = text.replace(Regex("(?i)(?:socks5?|ssh)://[^\\s|\"'<>]+"), "<адрес с учётными данными скрыт>")
    return text
}
