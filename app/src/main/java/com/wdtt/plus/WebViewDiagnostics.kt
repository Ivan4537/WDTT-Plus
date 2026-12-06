package com.wdtt.plus

internal data class WebViewCapabilities(
    val packageName: String?,
    val versionName: String? = null,
    val messageListener: Boolean? = null,
    val documentStartScript: Boolean? = null,
    val lookupFailed: Boolean = false,
)

internal fun webViewDiagnosticItem(
    capabilities: WebViewCapabilities,
    accountMode: Boolean?,
    teamsMode: Boolean = false,
): DeviceCheckItem {
    val accountRequired = accountMode == true && !teamsMode
    val providerMissing = capabilities.packageName.isNullOrBlank()
    val channelMissing = capabilities.messageListener == false
    val earlyScriptMissing = capabilities.documentStartScript == false
    fun feature(value: Boolean?) = when (value) {
        true -> "поддерживается"
        false -> "не поддерживается"
        null -> "не удалось проверить"
    }
    val details = buildString {
        append(if (capabilities.lookupFailed) "Не удалось определить активный компонент WebView."
            else if (providerMissing) "Активный компонент WebView не найден."
            else "Активный компонент: ${capabilities.packageName}; версия: ${capabilities.versionName ?: "неизвестна"}.")
        if (!providerMissing) {
            append(" Канал сообщений (WEB_MESSAGE_LISTENER): ${feature(capabilities.messageListener)}.")
            append(" Ранний запуск скриптов (DOCUMENT_START_SCRIPT): ${feature(capabilities.documentStartScript)}.")
        }
        append(when {
            teamsMode -> " В режиме «Без аккаунта» WebView не нужен для подключения."
            accountRequired && channelMissing -> " Без канала сообщений встроенный вход в режиме «С аккаунтом» недоступен."
            accountRequired && earlyScriptMissing -> " Вход использует запуск скрипта после загрузки страницы; возможны задержки завершения входа."
            accountRequired -> " Режим «С аккаунтом» использует WebView для входа в ВК."
            accountMode == false -> " В режиме «Анонимно» WebView может понадобиться для капчи и встроенных страниц."
            else -> " WebView используется для встроенного входа и капчи; режим ВК не определён."
        })
        append(" Успешный вход и работа капчи этой проверкой не подтверждаются.")
    }
    val needsAttention = !teamsMode &&
        ((!capabilities.lookupFailed && providerMissing) || (accountRequired && (channelMissing || earlyScriptMissing)))
    return DeviceCheckItem(
        title = "WebView",
        status = when {
            capabilities.lookupFailed -> "не удалось проверить"
            providerMissing -> "не найден"
            accountRequired && channelMissing -> "встроенный вход недоступен"
            accountRequired && earlyScriptMissing -> "ограниченные возможности входа"
            else -> capabilities.packageName.orEmpty()
        },
        details = details,
        recommendation = if (needsAttention) {
            "Обновите совместимый WebView и выберите его активным компонентом, если прошивка это позволяет. " +
                "Установка отдельного WebView Dev не переключает компонент автоматически. " +
                "После переключения повторите проверку и сравните активный пакет и версию."
        } else "",
        // Available APIs do not establish compatibility with the current login page.
        severity = if (needsAttention) DeviceCheckSeverity.Warning else DeviceCheckSeverity.Info,
        action = if (needsAttention) DeviceCheckAction.WebViewSettings else null,
    )
}
