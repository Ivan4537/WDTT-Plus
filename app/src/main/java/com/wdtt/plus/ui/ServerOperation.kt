package com.wdtt.plus.ui

internal const val SERVER_OPERATION_RUNTIME = "/var/lib/wdtt-server-installer/update-runtime/runtime"

private fun operationQuote(value: String) = "'" + value.replace("'", "'\"'\"'") + "'"

/** Copy uploads into a private directory owned by the account running the supervisor. */
internal fun serverOperationArmScript(
    staging: String,
    attempt: String,
    runtimeSha256: String,
    recoverySha256: String,
): String {
    require(runCatching { java.util.UUID.fromString(attempt).toString() == attempt }.getOrDefault(false))
    require(Regex("[0-9a-f]{64}").matches(runtimeSha256))
    require(Regex("[0-9a-f]{64}").matches(recoverySha256))
    return """
        set -euo pipefail
        umask 077
        runtime=${operationQuote("$staging/server-operation")}
        recovery=${operationQuote("$staging/recovery.sh")}
        for source in "${'$'}runtime" "${'$'}recovery"; do
          [ -f "${'$'}source" ] && [ ! -L "${'$'}source" ] && [ "${'$'}(stat -c %h -- "${'$'}source")" = 1 ] || {
            echo 'error: небезопасный файл подготовки восстановления'; exit 2;
          }
        done
        bootstrap=${'$'}(mktemp -d /var/tmp/wdtt-operation-arm.XXXXXX)
        trap 'rm -rf -- "${'$'}bootstrap"' EXIT
        cp -- "${'$'}runtime" "${'$'}bootstrap/runtime"
        cp -- "${'$'}recovery" "${'$'}bootstrap/recovery.sh"
        chmod 700 "${'$'}bootstrap/runtime"
        chmod 600 "${'$'}bootstrap/recovery.sh"
        [ "${'$'}(sha256sum -- "${'$'}bootstrap/runtime" | cut -d ' ' -f1)" = ${operationQuote(runtimeSha256)} ] &&
          [ "${'$'}(sha256sum -- "${'$'}bootstrap/recovery.sh" | cut -d ' ' -f1)" = ${operationQuote(recoverySha256)} ] || {
            echo 'error: файлы подготовки восстановления не прошли проверку'; exit 2;
          }
        "${'$'}bootstrap/runtime" arm ${operationQuote(attempt)} "${'$'}bootstrap/recovery.sh"
    """.trimIndent()
}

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
