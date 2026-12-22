package com.wdtt.plus.ui

import org.json.JSONObject

internal fun deployBotSettingsIssue(adminId: String, botToken: String, disableBot: Boolean = false): String? {
    val admin = adminId.trim()
    val token = botToken.trim()
    if (disableBot && (admin.isNotEmpty() || token.isNotEmpty())) return "Выберите одно действие: настроить бота или отключить его."
    if (admin.isEmpty() && token.isEmpty()) return null
    if (admin.isEmpty() || token.isEmpty()) return "Для Telegram-бота заполните ID администратора и токен."
    if (admin.toLongOrNull() == null || admin.toLongOrNull() == 0L) return "ID администратора должен быть ненулевым числом."
    if (token.length > 256 || !token.matches(Regex("[0-9]+:[A-Za-z0-9_-]+"))) return "Проверьте формат токена Telegram-бота."
    return null
}

internal fun mergeDeployInstallSettings(
    currentJson: String?, mainPassword: String, adminId: String, botToken: String,
    dns: String, ports: String, disableBot: Boolean = false,
): String {
    require(deployBotSettingsIssue(adminId, botToken, disableBot) == null) {
        deployBotSettingsIssue(adminId, botToken, disableBot).orEmpty()
    }
    val selectedPorts = ports.ifBlank {
        currentJson?.let(::JSONObject)?.optString("default_ports").orEmpty().ifBlank { "56000,56001,9000" }
    }
    val portValues = selectedPorts.split(',').map { it.toIntOrNull() }
    require(portValues.size == 3 && portValues.all { it != null && it in 1..65535 } && portValues[0] != portValues[1]) {
        "Укажите корректные порты DTLS, WireGuard и локального подключения."
    }
    val database = currentJson?.let(::JSONObject) ?: JSONObject()
        .put("main_password", mainPassword)
        .put("passwords", JSONObject()).put("devices", JSONObject())
        .put("admin_id", "").put("bot_token", "").put("max_passwords", 50)
    if (currentJson != null) {
        validatePasswordsDbForPreserving(database, mainPassword)
        require(mainPassword.isBlank() || database.optString("main_password").isBlank() || database.optString("main_password") == mainPassword) {
            "Для обновления укажите текущий главный пароль TARVIS. Обновление не заменяет пароль существующего сервера."
        }
    }
    // An empty local bot form means 'keep the server bot', as in the setup wizard.
    // Patch the stable, stopped-server database, never a cached client snapshot.
    if (disableBot) {
        database.put("admin_id", "").put("bot_token", "")
    } else if (adminId.isNotBlank()) {
        database.put("admin_id", adminId.trim()).put("bot_token", botToken.trim())
    }
    if (database.optString("main_password").isBlank()) database.put("main_password", mainPassword)
    if (dns.isNotBlank() || currentJson == null || database.optString("dns").isBlank()) {
        database.put("dns", normalizedDeployDns(dns.ifBlank { "1.1.1.1" }))
    }
    database.put("default_ports", selectedPorts)
    validatePasswordsDbStructure(database)
    return database.toString(2)
}

internal fun validateAppliedDeployInstallSettings(expectedJson: String, actualJson: String) {
    val expected = JSONObject(expectedJson)
    val actual = JSONObject(actualJson)
    for (field in listOf("main_password", "admin_id", "bot_token", "dns", "default_ports")) {
        check(expected.optString(field) == actual.optString(field)) {
            "Сервер не подтвердил сохранение настройки $field; обновление будет отменено."
        }
    }
}
