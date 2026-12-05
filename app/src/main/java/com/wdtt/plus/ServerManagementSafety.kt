package com.wdtt.plus

/** Same lock/journals as all three deployment clients. No ownership transfer. */
internal fun serverManagementGuardScript(
    lock: String = "/run/lock/wdtt-plus-update.lock",
    appTransaction: String = "/var/tmp/wdtt-plus-update-backup",
    manualTransaction: String = "/var/lib/wdtt-server-installer/transaction",
    jsonError: Boolean = true,
): String {
    fun quote(value: String) = "'" + value.replace("'", "'\"'\"'") + "'"
    return "LOCK=${quote(lock)}\nAPP_TRANSACTION=${quote(appTransaction)}\nMANUAL_TRANSACTION=${quote(manualTransaction)}\n" + """
        set -e
        umask 077
        wdtt_management_blocked() {
            ${if (jsonError) """printf '%s\n' '{"ok":false,"code":"operation_in_progress","message":"Операция сервера ещё выполняется или требует завершения. Завершите обновление или восстановление и обновите состояние. Данные не изменены."}'""" else """echo 'WDTT_ERROR=operation_in_progress'; echo 'error: На сервере выполняется или не завершено обновление, восстановление либо другая операция управления. Завершите её и обновите состояние. Данные не изменены.'"""}
            exit 75
        }
        [ ! -L "${'$'}LOCK" ] || wdtt_management_blocked
        if [ ! -e "${'$'}LOCK" ]; then (set -C; : > "${'$'}LOCK") 2>/dev/null || true; fi
        [ -f "${'$'}LOCK" ] && [ ! -L "${'$'}LOCK" ] && [ "${'$'}(stat -c %h "${'$'}LOCK")" = 1 ] &&
            [ "${'$'}(stat -c %u "${'$'}LOCK")" = "${'$'}(id -u)" ] || wdtt_management_blocked
        exec 9<"${'$'}LOCK"
        flock -n 9 || wdtt_management_blocked
        for wdtt_pending in "${'$'}APP_TRANSACTION" "${'$'}MANUAL_TRANSACTION"; do
            [ ! -e "${'$'}wdtt_pending" ] && [ ! -L "${'$'}wdtt_pending" ] || wdtt_management_blocked
        done
    """.trimIndent() + "\n"
}

internal fun serverManagementRestartScript(
    lock: String = "/run/lock/wdtt-plus-update.lock",
    appTransaction: String = "/var/tmp/wdtt-plus-update-backup",
    manualTransaction: String = "/var/lib/wdtt-server-installer/transaction",
): String = serverManagementGuardScript(lock, appTransaction, manualTransaction) + "systemctl restart wdtt\n"

internal fun guardServerScript(script: String, safeReadOnly: Boolean): String =
    if (safeReadOnly) script else serverManagementGuardScript(jsonError = false) + script
