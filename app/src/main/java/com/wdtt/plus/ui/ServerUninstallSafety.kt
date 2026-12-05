package com.wdtt.plus.ui

import com.wdtt.plus.serverManagementGuardScript

/** One SSH command holds the shared deployment lock until the final inspection. */
internal fun serverUninstallScript(
    mode: ServerUninstallMode,
    script: String,
    pathPrefix: String = "",
): String {
    val prefix = pathPrefix.trimEnd('/')
    return serverManagementGuardScript(
        lock = "$prefix/run/lock/wdtt-plus-update.lock",
        appTransaction = "$prefix/var/tmp/wdtt-plus-update-backup",
        manualTransaction = "$prefix/var/lib/wdtt-server-installer/transaction",
        jsonError = false,
    ) + "\nwdtt_uninstall_owner_probe() {\n" + standaloneInstallerOwnershipProbeScript(prefix) +
        "\n}\nwdtt_uninstall_inspect() {\n" + serverInstallationTraceProbeScript(prefix) +
        "\n}\nWDTT_UNINSTALL_ROOT=${shellQuote(prefix)}\n" +
        "WDTT_UNINSTALL_MODE=${shellQuote(if (mode == ServerUninstallMode.PreserveData) "preserve" else "all")}\n" + script
}

internal data class ServerUninstallOutcome(
    val preserved: Boolean,
    val legacyRuleCount: Int,
    val installerStateRemains: Boolean = false,
    val networkSettingsRemain: Boolean = false,
) {
    val message: String
        get() = if (legacyRuleCount == 0 && !installerStateRemains && !networkSettingsRemain) "success" else buildString {
            append("Сервер удалён${if (preserved) ", данные сохранены" else ""}. ")
            if (legacyRuleCount > 0) append("Остались старые перенесённые правила firewall: $legacyRuleCount. Их принадлежность не подтверждена; требуется проверка владельцем сервера. ")
            if (installerStateRemains) append("Данные отдельного установщика сохранены: они не принадлежат Android-установке.")
            if (networkSettingsRemain) append(" Сетевые настройки без подтверждённого владельца сохранены; проверьте их отдельно.")
        }.trim()
}

internal fun parseServerUninstallOutcome(output: String): ServerUninstallOutcome {
    fun marker(name: String): String {
        val values = Regex("^$name=(.*)$", RegexOption.MULTILINE).findAll(output).toList()
        require(values.size == 1) { "Сервер не подтвердил результат удаления. Повторите проверку." }
        return values.single().groupValues[1]
    }
    val result = marker("WDTT_UNINSTALL_RESULT")
    require(result in setOf("removed", "preserved")) { "Сервер не подтвердил завершение удаления." }
    val count = marker("WDTT_UNINSTALL_LEGACY_RULES").toIntOrNull()
    require(count != null && count in 0..100_000) { "Не удалось проверить остатки firewall." }
    val installer = marker("WDTT_UNINSTALL_INSTALLER_STATE")
    require(installer in setOf("0", "1")) { "Не удалось проверить состояние отдельного установщика." }
    val network = Regex("^WDTT_UNINSTALL_NETWORK_REMAINS=([01])$", RegexOption.MULTILINE).findAll(output).toList()
    require(network.size <= 1) { "Не удалось проверить оставшиеся сетевые настройки." }
    return ServerUninstallOutcome(preserved = result == "preserved", legacyRuleCount = count, installerStateRemains = installer == "1", networkSettingsRemain = network.singleOrNull()?.groupValues?.get(1) == "1")
}
