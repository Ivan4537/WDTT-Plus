package com.wdtt.plus

internal val teamsCredentialStages = mapOf(
    "guest" to "получение гостевого доступа",
    "session" to "открытие гостевой сессии",
    "token" to "доступ к звонкам",
    "login" to "вход в сервис звонков",
    "call" to "подготовка звонка",
    "turn" to "получение реквизитов подключения",
    "storage" to "локальное хранилище",
    "group" to "подготовка потоков",
    "request" to "запрос к сервису",
)
internal fun validTeamsFailureCode(code: String): Boolean = code in setOf(
    "NETWORK", "LIMIT", "RETRY_REQUIRED", "STORAGE", "RESPONSE",
) || code.matches(Regex("API_[0-9]{1,6}|HTTP_[1-5][0-9]{2}"))

internal data class TeamsCredentialFailure(val stage: String, val code: String, val retrying: Boolean = false, val group: Int = 0) {
    val message: String get() = if (retrying) {
        "Получение гостевого доступа пока не завершено. Приложение подождёт и повторит запрос автоматически при доступной сети. Работающие каналы сохраняются. Можно отключиться или выбрать другой режим ВК."
    } else if (stage in setOf("guest", "call") && (code == "NETWORK" || code == "RESPONSE" || code.startsWith("HTTP_5"))) {
        "Ответ ВК Teams на создание не получен. Сохранённые данные не удалены. Подождите минуту и нажмите «Подключить» снова. Повторное создание не запускалось автоматически. Можно выбрать другой режим ВК."
    } else when (code) {
        "NETWORK" -> if (stage in setOf("guest", "call"))
            "Ответ ВК Teams на создание не получен. Сохранённые данные не удалены. Подождите минуту и нажмите «Подключить» снова. Повторное создание не запускалось автоматически. Можно выбрать другой режим ВК."
            else "Не удалось связаться с ВК Teams. Проверьте сеть и повторите подключение. Сохранённые данные не удалены."
        "LIMIT", "HTTP_429" -> "Запросы временно ограничены. Подождите несколько минут и повторите подключение. Можно выбрать другой режим ВК."
        "RETRY_REQUIRED" -> "Ответ на прошлую попытку не получен. Подождите минуту и нажмите «Подключить» снова. Повторное создание не запускалось автоматически. Можно выбрать другой режим ВК."
        "STORAGE" -> "Не удалось открыть сохранённый гостевой доступ. В параметрах режима ВК нажмите «Обновить гостевой доступ» и подключитесь снова. Остальные данные профиля сохранятся."
        else -> "ВК Teams не предоставил гостевой доступ. Повторите подключение позже или выберите другой режим ВК. Данные профиля сохранены."
    }
    val log: String get() = "[ВК Teams] ${teamsCredentialStages.getValue(stage)}; код $code; ${if (retrying) "ожидание повтора" else "нужно действие"}. $message"
}

internal fun parseTeamsCredentialFailure(line: String): TeamsCredentialFailure? {
    val parts = line.split('|')
    if (parts.size !in 3..4 || parts[0] !in setOf("TEAMS_ERROR", "TEAMS_RETRY") || parts[2] !in teamsCredentialStages || !validTeamsFailureCode(parts[1])) return null
    val group = if (parts.size == 4) parts[3].toIntOrNull()?.takeIf { it in 0..15 } ?: return null else 0
    return TeamsCredentialFailure(parts[2], parts[1], retrying = parts[0] == "TEAMS_RETRY", group = group)
}

internal fun parseTeamsReadyGroup(line: String): Int? {
    val parts = line.split('|')
    return if (parts.size == 2 && parts[0] == "TEAMS_READY") parts[1].toIntOrNull()?.takeIf { it in 0..15 } else null
}
