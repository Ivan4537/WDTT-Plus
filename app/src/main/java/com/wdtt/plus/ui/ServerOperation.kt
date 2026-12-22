package com.wdtt.plus.ui

internal const val SERVER_OPERATION_RUNTIME = "/var/lib/wdtt-server-installer/update-runtime/runtime"

private fun operationQuote(value: String) = "'" + value.replace("'", "'\"'\"'") + "'"

internal fun serverOperationStepScript(attempt: String, command: String): String {
    require(runCatching { java.util.UUID.fromString(attempt).toString() == attempt }.getOrDefault(false))
    return """
        set -euo pipefail
        umask 077
        step=${'$'}(mktemp /var/tmp/wdtt-operation-step.XXXXXX)
        trap 'rm -f -- "${'$'}step"' EXIT
        printf '%s\n' ${operationQuote(command)} > "${'$'}step"
        ${operationQuote(SERVER_OPERATION_RUNTIME)} step ${operationQuote(attempt)} "${'$'}step"
    """.trimIndent()
}

/** Recovery owns no credentials; it uses the existing checked transaction. */
internal fun serverOperationRecoveryScript(attempt: String, paths: ServerUpdatePaths = ServerUpdatePaths()): String {
    val context = serverUpdateShellContext(paths)
    return context + "\n" + """
        [ -e "${'$'}BACKUP" ] || [ -L "${'$'}BACKUP" ] || exit 0
        wdtt_regular "${'$'}BACKUP/attempt" && [ "${'$'}(cat "${'$'}BACKUP/attempt")" = ${operationQuote(attempt)} ] || exit 2
        phase=${'$'}(cat "${'$'}BACKUP/state")
        case "${'$'}phase" in
          committed)
            if [ -f "${'$'}BACKUP/was_active" ] || [ ! -f "${'$'}BACKUP/had_service" ]; then
              ${cleanupServerUpdateBackupScript(paths = paths, attemptId = attempt)}
            else
              ${cleanupServerUpdateBackupScript(paths = paths, attemptId = attempt, allowStopped = true)}
            fi
            ;;
          preparing|preparation_failed)
            ${cancelServerUpdatePreparationScript(paths = paths, attemptId = attempt)}
            ;;
          prepared|applying|rolling_back)
            ${rollbackServerUpdateScript(paths = paths, attemptId = attempt)}
            ;;
          *) exit 2 ;;
        esac
    """.trimIndent()
}
