package com.wdtt.plus.ui

/** Paths are injectable only for host-free shell tests; production uses the canonical paths. */
internal data class ServerUpdatePaths(
    val backup: String = "/var/tmp/wdtt-plus-update-backup",
    val config: String = "/etc/wdtt",
    val binary: String = "/usr/local/bin/wdtt-server",
    val unit: String = "/etc/systemd/system/wdtt.service",
    val lock: String = "/run/lock/wdtt-plus-update.lock",
    val ownership: String = "/var/lib/wdtt-server-installer/ownership",
    val manualTransaction: String = "/var/lib/wdtt-server-installer/transaction",
)

internal const val SERVER_UPDATE_PREPARE_TIMEOUT_MS = 180_000L
internal const val SERVER_UPDATE_TARGET_VERSION = 24

/** Local forms are initialization input, never a source of truth after update/import. */
internal fun shouldInitializeServerProfilesAfterDeploy(mode: DeployMode, hasImport: Boolean): Boolean =
    !hasImport && mode in setOf(DeployMode.FreshInstall, DeployMode.ResetAll)

private fun updateQuote(value: String) = "'" + value.replace("'", "'\"'\"'") + "'"

internal fun serverUpdateShellContext(paths: ServerUpdatePaths = ServerUpdatePaths()): String = """
    set -euo pipefail
    umask 077
    BACKUP=${updateQuote(paths.backup)}
    CONFIG=${updateQuote(paths.config)}
    BINARY=${updateQuote(paths.binary)}
    UNIT=${updateQuote(paths.unit)}
    LOCK=${updateQuote(paths.lock)}
    OWNERSHIP=${updateQuote(paths.ownership)}
    MANUAL_TRANSACTION=${updateQuote(paths.manualTransaction)}
    wdtt_supported_version() {
      local version
      version=${'$'}(timeout 10 "${'$'}BINARY" --version 2>/dev/null) || version=unknown
      [[ "${'$'}version" =~ ^[0-9]{1,6}${'$'} ]] && [ "${'$'}version" -gt 0 ] && [ "${'$'}version" -le $SERVER_UPDATE_TARGET_VERSION ] || {
        echo 'error: версия сервера новее приложения или не подтверждена; используйте актуальное приложение'; exit 2;
      }
    }
    wdtt_no_manual_owner() {
      [ ! -e "${'$'}OWNERSHIP" ] && [ ! -L "${'$'}OWNERSHIP" ] &&
        [ ! -e "${'$'}MANUAL_TRANSACTION" ] && [ ! -L "${'$'}MANUAL_TRANSACTION" ] || {
        echo 'error: сервер управляется ручным установщиком или его транзакция не завершена'; exit 2;
      }
      if wdtt_regular "${'$'}UNIT" && grep -Fqx '# Managed by WDTT Plus standalone server installer' "${'$'}UNIT"; then
        echo 'error: сначала передайте управление командой handoff-android'; exit 2;
      fi
    }
    wdtt_app_install() {
      wdtt_no_manual_owner
      if wdtt_regular "${'$'}UNIT" && wdtt_regular "${'$'}BINARY" && [ -x "${'$'}BINARY" ] &&
        wdtt_regular "${'$'}CONFIG/passwords.json" && [ -s "${'$'}CONFIG/passwords.json" ] &&
        wdtt_regular "${'$'}CONFIG/wg-keys.dat" && [ -s "${'$'}CONFIG/wg-keys.dat" ] &&
        grep -Eq '^ExecStart=/usr/local/bin/wdtt-server([[:space:]]|${'$'})' "${'$'}UNIT" &&
        grep -Eq '(^|[[:space:]])-config-dir[[:space:]]+/etc/wdtt([[:space:]]|${'$'})' "${'$'}UNIT"; then
        if grep -Fqx '# Managed by WDTT Plus Android deploy' "${'$'}UNIT"; then
          if grep -Fqx '# WDTT deploy compatibility: 1' "${'$'}UNIT"; then wdtt_supported_version; return 0; fi
        elif ! grep -q '^# WDTT deploy compatibility:' "${'$'}UNIT" && grep -Fq wdtt0 "${'$'}UNIT"; then wdtt_supported_version; return 0; fi
      elif [ ! -e "${'$'}UNIT" ] && [ ! -L "${'$'}UNIT" ] && [ ! -e "${'$'}BINARY" ] && [ ! -L "${'$'}BINARY" ] &&
        wdtt_regular "${'$'}CONFIG/passwords.json" && [ -s "${'$'}CONFIG/passwords.json" ] &&
        wdtt_regular "${'$'}CONFIG/wg-keys.dat" && [ -s "${'$'}CONFIG/wg-keys.dat" ]; then
        if { wdtt_regular "${'$'}CONFIG/.android-deploy-preserved" &&
             [ "${'$'}(cat "${'$'}CONFIG/.android-deploy-preserved")" = 'Preserved by WDTT Plus Android deploy' ]; } ||
           { [ ! -e "${'$'}CONFIG/.android-deploy-preserved" ] && [ ! -L "${'$'}CONFIG/.android-deploy-preserved" ] &&
             [ -z "${'$'}(find "${'$'}CONFIG" -mindepth 1 -maxdepth 1 ! -name passwords.json ! -name wg-keys.dat -print -quit)" ]; }; then return 0; fi
      fi
      echo 'error: владелец установки изменился; повторите проверку сервера'; exit 2
    }
    wdtt_incomplete_app_install() {
      wdtt_no_manual_owner
      for path in "${'$'}UNIT" "${'$'}BINARY" "${'$'}CONFIG/passwords.json" "${'$'}CONFIG/wg-keys.dat"; do
        [ ! -e "${'$'}path" ] && [ ! -L "${'$'}path" ] || wdtt_regular "${'$'}path" || exit 2
      done
      if wdtt_regular "${'$'}UNIT" && grep -Fqx '# Managed by WDTT Plus Android deploy' "${'$'}UNIT" &&
        grep -Fqx '# WDTT deploy compatibility: 1' "${'$'}UNIT"; then return 0; fi
      if [ ! -e "${'$'}UNIT" ] && [ ! -L "${'$'}UNIT" ] && [ ! -e "${'$'}BINARY" ] && [ ! -L "${'$'}BINARY" ] &&
        wdtt_safe_tree "${'$'}CONFIG" && wdtt_regular "${'$'}CONFIG/passwords.json" && [ -s "${'$'}CONFIG/passwords.json" ] &&
        [ -z "${'$'}(find "${'$'}CONFIG" -mindepth 1 -maxdepth 1 ! -name passwords.json -print -quit)" ]; then return 0; fi
      echo 'error: неполная установка изменилась; повторите проверку перед сбросом'; exit 2
    }
    wdtt_lock() {
      command -v flock >/dev/null || { echo 'error: для безопасного обновления требуется flock'; exit 2; }
      [ ! -L "${'$'}LOCK" ] || { echo 'error: небезопасный файл блокировки обновления'; exit 2; }
      if [ ! -e "${'$'}LOCK" ]; then
        # Atomic exclusive creation; never truncate an existing path in a
        # shared lock directory, including one created between these checks.
        (set -C; : > "${'$'}LOCK") 2>/dev/null || true
      fi
      wdtt_regular "${'$'}LOCK" && [ "${'$'}(stat -c %u "${'$'}LOCK")" = "${'$'}(id -u)" ] &&
        [ "${'$'}(stat -c %h "${'$'}LOCK")" = 1 ] || exit 2
      exec 9<"${'$'}LOCK"
      flock -n 9 || { echo 'error: другая операция обновления ещё выполняется'; exit 2; }
    }
    wdtt_update_phase() {
      printf '%s\n' "${'$'}1" > "${'$'}BACKUP/state.next"
      mv -f -- "${'$'}BACKUP/state.next" "${'$'}BACKUP/state"
      sync -f "${'$'}BACKUP"
    }
    wdtt_regular() { [ -f "${'$'}1" ] && [ ! -L "${'$'}1" ] && [ "${'$'}(stat -c %h "${'$'}1")" = 1 ]; }
    wdtt_rollback_new_input() {
      # Владение правилами записано в новом unit, формат общей копии прежний.
      # Only a new service or this exact replacement attempt owns new rules.
      wdtt_regular "${'$'}UNIT" || return 0
      if [ -f "${'$'}BACKUP/had_service" ]; then
        grep -Fqx "# WDTT Windows replacement installation: ${'$'}(cat "${'$'}BACKUP/attempt")" "${'$'}UNIT" || return 0
      fi
      local rules protocol port status extra count=0
      rules=${'$'}(sed -n 's/^# WDTT Windows fresh INPUT rule: //p' "${'$'}UNIT") || return 3
      [ -n "${'$'}rules" ] || return 0
      grep -Fqx '# Managed by WDTT Plus Android deploy' "${'$'}UNIT" && grep -Fqx '# WDTT deploy compatibility: 1' "${'$'}UNIT" || return 3
      # Проверяем все записи до удаления. Текст unit не исполняется.
      while read -r protocol port status extra; do
        [ -z "${'$'}extra" ] && [[ "${'$'}protocol" =~ ^(tcp|udp)${'$'} ]] && [[ "${'$'}port" =~ ^[1-9][0-9]{0,4}${'$'} ]] && [ "${'$'}port" -le 65535 ] && [[ "${'$'}status" =~ ^(present|absent)${'$'} ]] || return 3
        count=${'$'}((count + 1))
      done <<< "${'$'}rules"
      { [ "${'$'}count" = 2 ] || [ "${'$'}count" = 3 ]; } && command -v iptables >/dev/null || return 3
      while read -r protocol port status; do
        [ "${'$'}protocol" = udp ] || continue # Historical SSH permits must not cut off recovery.
        [ "${'$'}status" = absent ] || continue
        extra=0; iptables -w 5 -C INPUT -p "${'$'}protocol" --dport "${'$'}port" -m comment --comment WDTT_MANAGED -j ACCEPT >/dev/null 2>&1 || extra=${'$'}?
        case "${'$'}extra" in
          0) iptables -w 5 -D INPUT -p "${'$'}protocol" --dport "${'$'}port" -m comment --comment WDTT_MANAGED -j ACCEPT || return 3 ;;
          1) : ;; # Уже удалено предыдущей прерванной попыткой отката.
          *) return 3 ;;
        esac
      done <<< "${'$'}rules"
    }
    wdtt_private_backup() {
      [ -d "${'$'}BACKUP" ] && [ ! -L "${'$'}BACKUP" ] &&
        [ "${'$'}(stat -c %u "${'$'}BACKUP")" = "${'$'}(id -u)" ] &&
        [ "${'$'}(stat -c %a "${'$'}BACKUP")" = 700 ]
    }
    wdtt_safe_tree() {
      [ -d "${'$'}1" ] && [ ! -L "${'$'}1" ] || return 1
      local unsafe
      unsafe=${'$'}(find "${'$'}1" -mindepth 1 \( -type l -o ! \( -type f -o -type d \) -o \( -type f -links +1 \) \) -print -quit) || return 1
      [ -z "${'$'}unsafe" ]
    }
    wdtt_manifest() {
      (cd "${'$'}BACKUP"; find . -mindepth 1 -type f \
        ! -path ./state ! -path ./state.next ! -path ./checksums \
        ! -path ./failure -print0 | LC_ALL=C sort -z | xargs -0 -r sha256sum --)
    }
    wdtt_quarantine() {
      local destination
      destination=${'$'}(mktemp -d "${'$'}{BACKUP}.incomplete.XXXXXX")
      mv -T -- "${'$'}BACKUP" "${'$'}destination/copy"
      sync -f "${'$'}(dirname "${'$'}BACKUP")"
      printf 'WDTT_UPDATE_ARCHIVE=%s\n' "${'$'}destination"
    }
    wdtt_discard_backup() {
      local destination
      destination=${'$'}(mktemp -d "${'$'}{BACKUP}.completed.XXXXXX")
      mv -T -- "${'$'}BACKUP" "${'$'}destination/copy"
      sync -f "${'$'}(dirname "${'$'}BACKUP")"
      # Retain the verified copy, including after a successful operation. Moving
      # it out of the active path unblocks deploy without destroying recovery.
    }
    wdtt_stop_service() {
      if ! systemctl stop wdtt; then
        [ "${'$'}(systemctl show -p LoadState --value wdtt)" = not-found ] &&
          ! systemctl is-active --quiet wdtt && command -v pgrep >/dev/null &&
          ! pgrep -x wdtt-server >/dev/null || return 1
      fi
      ! systemctl is-active --quiet wdtt
    }
    wdtt_mount_safety() {
      (
        while IFS=' ' read -r mount_id mount_parent mount_device mount_root mount_path mount_rest; do
          printf -v mount_path '%b' "${'$'}mount_path"
          case "${'$'}mount_path" in "${'$'}CONFIG"|"${'$'}CONFIG"/*|"${'$'}BINARY"|"${'$'}UNIT") exit 2 ;; esac
        done < /proc/self/mountinfo
      )
    }
    wdtt_cleanup_network() {
      [ -e "${'$'}CONFIG/.network-state.json" ] || [ -L "${'$'}CONFIG/.network-state.json" ] || return 0
      wdtt_regular "${'$'}BINARY" && [ -x "${'$'}BINARY" ] || return 3
      "${'$'}BINARY" -config-dir "${'$'}CONFIG" -network-cleanup >/dev/null || return 3
    }
    wdtt_empty_install() {
      wdtt_no_manual_owner
      [ ! -e "${'$'}BINARY" ] && [ ! -L "${'$'}BINARY" ] && [ ! -e "${'$'}UNIT" ] && [ ! -L "${'$'}UNIT" ] || return 2
      [ ! -e "${'$'}CONFIG" ] && [ ! -L "${'$'}CONFIG" ] || {
        wdtt_safe_tree "${'$'}CONFIG" && [ "${'$'}(stat -c %u "${'$'}CONFIG")" = "${'$'}(id -u)" ] && [ "${'$'}(stat -c %a "${'$'}CONFIG")" = 700 ] && [ -z "${'$'}(find "${'$'}CONFIG" -mindepth 1 -print -quit)" ] || return 2
      }
      [ "${'$'}(systemctl show -p LoadState --value wdtt)" = not-found ] || return 2
      ! systemctl is-active --quiet wdtt || return 2
    }
""".trimIndent()

/** A stopped daemon cannot rewrite passwords.json/server.log between copy and comparison. */
internal fun prepareServerUpdateRollbackScript(
    paths: ServerUpdatePaths = ServerUpdatePaths(),
    attemptId: String = java.util.UUID.randomUUID().toString(),
    allowIncomplete: Boolean = false,
    allowFresh: Boolean = false,
): String =
    serverUpdateShellContext(paths) + "\n" + """
    wdtt_lock
    wdtt_mount_safety
    ${if (allowFresh) "wdtt_empty_install" else if (allowIncomplete) "wdtt_incomplete_app_install" else "wdtt_app_install"}
    [ ! -e "${'$'}BACKUP" ] && [ ! -L "${'$'}BACKUP" ] || { echo WDTT_UPDATE_BACKUP=stale; exit 3; }
    stage=preflight
    for tool in cp cmp diff sha256sum find sort xargs stat mktemp du df awk sync; do
      command -v "${'$'}tool" >/dev/null || { printf 'error: для безопасного обновления требуется %s\n' "${'$'}tool"; exit 4; }
    done
    [ ! -e "${'$'}CONFIG" ] || wdtt_safe_tree "${'$'}CONFIG" || { echo 'error: небезопасная конфигурация'; exit 4; }
    [ ! -L "${'$'}CONFIG" ] || exit 4
    for path in "${'$'}BINARY" "${'$'}UNIT"; do
      [ ! -e "${'$'}path" ] && [ ! -L "${'$'}path" ] || wdtt_regular "${'$'}path" || exit 4
    done
    # Refuse an obviously impossible snapshot before interrupting a healthy service.
    # This is only preflight; a later ENOSPC is still handled by the preparation trap.
    required_kib=32768
    for path in "${'$'}CONFIG" "${'$'}BINARY" "${'$'}UNIT"; do
      if [ -e "${'$'}path" ]; then
        size_kib=${'$'}(du -sk -- "${'$'}path" | awk '{print ${'$'}1}')
        [[ "${'$'}size_kib" =~ ^[0-9]+${'$'} ]] || exit 4
        required_kib=${'$'}((required_kib + size_kib))
      fi
    done
    available_kib=${'$'}(df -Pk -- "${'$'}(dirname "${'$'}BACKUP")" | awk 'NR==2 {print ${'$'}4}')
    [[ "${'$'}available_kib" =~ ^[0-9]+${'$'} ]] && [ "${'$'}available_kib" -ge "${'$'}required_kib" ] || {
      echo 'error: недостаточно свободного места для полной страховочной копии'; exit 4;
    }
    install -d -m 700 "${'$'}BACKUP"
    ready=0
    wdtt_prepare_exit() {
      local status=${'$'}?
      trap - EXIT HUP INT TERM
      if [ "${'$'}ready" = 0 ]; then
        set +e
        printf '%s\n' "${'$'}stage" > "${'$'}BACKUP/failure"
        wdtt_update_phase preparation_failed
        restored=1
        if [ -f "${'$'}BACKUP/was_active" ]; then
          systemctl start wdtt && systemctl is-active --quiet wdtt || restored=0
        fi
        if [ "${'$'}restored" = 1 ]; then wdtt_quarantine; fi
        printf 'error: подготовка страховочной копии остановлена на этапе %s (код %s)\n' "${'$'}stage" "${'$'}status"
        [ "${'$'}status" != 0 ] || status=1
      fi
      exit "${'$'}status"
    }
    trap wdtt_prepare_exit EXIT
    trap 'exit 129' HUP
    trap 'exit 130' INT
    trap 'exit 143' TERM
    stage=journal
    printf '2\n' > "${'$'}BACKUP/format"
    printf '%s\n' ${updateQuote(attemptId)} > "${'$'}BACKUP/attempt"
    wdtt_update_phase preparing
    stage=service_state
    if systemctl is-active --quiet wdtt; then
      wdtt_regular "${'$'}UNIT" || exit 4
      touch "${'$'}BACKUP/was_active"
    fi
    if systemctl is-enabled --quiet wdtt; then touch "${'$'}BACKUP/was_enabled"; fi
    stage=stop_service
    if [ -f "${'$'}BACKUP/was_active" ]; then
      printf 'WDTT_PROGRESS|0.057|Создаю согласованную копию. Служба TARVIS приостановлена на время обновления…\n'
    fi
    # Also stop an inactive/starting unit: it must not activate during copying.
    wdtt_stop_service || exit 5
    wdtt_cleanup_network || exit 5
    stage=copy_config
    if [ -d "${'$'}CONFIG" ]; then
      cp -a -- "${'$'}CONFIG" "${'$'}BACKUP/config"
      wdtt_safe_tree "${'$'}BACKUP/config" || exit 5
      stage=verify_config
      # Compare in both directions: missing or extra files/directories are also a failure.
      diff -qr -- "${'$'}CONFIG" "${'$'}BACKUP/config" >/dev/null || exit 5
      touch "${'$'}BACKUP/had_config"
    fi
    stage=copy_binary
    if wdtt_regular "${'$'}BINARY"; then
      cp -a -- "${'$'}BINARY" "${'$'}BACKUP/wdtt-server"
      cmp -s -- "${'$'}BINARY" "${'$'}BACKUP/wdtt-server" || exit 5
      touch "${'$'}BACKUP/had_binary"
    fi
    stage=copy_unit
    if wdtt_regular "${'$'}UNIT"; then
      cp -a -- "${'$'}UNIT" "${'$'}BACKUP/wdtt.service"
      cmp -s -- "${'$'}UNIT" "${'$'}BACKUP/wdtt.service" || exit 5
      touch "${'$'}BACKUP/had_service"
    fi
    stage=manifest
    wdtt_manifest > "${'$'}BACKUP/checksums"
    stage=publish
    wdtt_update_phase prepared
    ready=1
    echo WDTT_UPDATE_BACKUP=ready
    """.trimIndent()

internal fun serverUpdateManifestProbe(): String = """
    if [ -e "${'$'}BACKUP/format" ] || [ -L "${'$'}BACKUP/format" ]; then
      wdtt_regular "${'$'}BACKUP/format" && [ "${'$'}(cat "${'$'}BACKUP/format")" = 2 ] ||
        wdtt_backup_result prepared_corrupted invalid_format
      wdtt_regular "${'$'}BACKUP/checksums" || wdtt_backup_result prepared_corrupted missing_checksums
      expected=${'$'}(cat "${'$'}BACKUP/checksums") || wdtt_backup_result prepared_corrupted unreadable_checksums
      actual=${'$'}(wdtt_manifest) || wdtt_backup_result prepared_corrupted unreadable_backup
      [ "${'$'}expected" = "${'$'}actual" ] || wdtt_backup_result prepared_corrupted checksum_mismatch
    elif [ -e "${'$'}BACKUP/checksums" ] || [ -L "${'$'}BACKUP/checksums" ] ||
         [ -e "${'$'}BACKUP/attempt" ] || [ -L "${'$'}BACKUP/attempt" ]; then
      wdtt_backup_result prepared_corrupted missing_format
    fi
""".trimIndent()

/** Interrupted preparation has not changed the installation; never restore a partial config. */
internal fun cancelServerUpdatePreparationScript(
    paths: ServerUpdatePaths = ServerUpdatePaths(),
    attemptId: String? = null,
): String =
    serverUpdateShellContext(paths) + "\n" + """
    wdtt_lock
    wdtt_no_manual_owner
    ${attemptId?.let(::serverUpdateAttemptGuard).orEmpty()}
    wdtt_private_backup || exit 2
    wdtt_safe_tree "${'$'}BACKUP" || exit 2
    wdtt_regular "${'$'}BACKUP/format" && [ "${'$'}(cat "${'$'}BACKUP/format")" = 2 ] || exit 2
    wdtt_regular "${'$'}BACKUP/state" || exit 2
    case "${'$'}(cat "${'$'}BACKUP/state")" in preparing|preparation_failed) ;; *) exit 2 ;; esac
    if [ ! -e "${'$'}BINARY" ] && [ ! -e "${'$'}UNIT" ]; then
      wdtt_empty_install || exit 3
      [ ! -e "${'$'}BACKUP/was_active" ] && [ ! -e "${'$'}BACKUP/was_enabled" ] || exit 3
    else wdtt_app_install; fi
    if [ -f "${'$'}BACKUP/was_active" ]; then
      systemctl start wdtt
      systemctl is-active --quiet wdtt || exit 3
    fi
    wdtt_quarantine
    echo WDTT_UPDATE_PREPARATION=cancelled
    """.trimIndent()

internal fun serverUpdateApplyGuardScript(
    command: String,
    attemptId: String,
    paths: ServerUpdatePaths = ServerUpdatePaths(),
): String =
    serverUpdateShellContext(paths) + "\n" + """
    wdtt_lock
    wdtt_no_manual_owner
    wdtt_regular "${'$'}BACKUP/state" || exit 2
    case "${'$'}(cat "${'$'}BACKUP/state")" in prepared|applying) ;; *) exit 2 ;; esac
    wdtt_regular "${'$'}BACKUP/attempt" && [ "${'$'}(cat "${'$'}BACKUP/attempt")" = ${updateQuote(attemptId)} ] || exit 2
    probe=${'$'}( (${serverUpdateRollbackProbeScript(paths.backup)}) )
    printf '%s\n' "${'$'}probe" | grep -qx 'WDTT_UPDATE_BACKUP_STATUS=prepared_valid' || exit 2
    wdtt_update_phase applying
    """.trimIndent() + "\n" + command

internal fun serverUpdateAttemptGuard(attemptId: String): String = """
    wdtt_regular "${'$'}BACKUP/attempt" && [ "${'$'}(cat "${'$'}BACKUP/attempt")" = ${updateQuote(attemptId)} ] || exit 2
""".trimIndent()

internal fun serverUpdateFailureDetail(output: String): String =
    redactRemoteDiagnostics(output).lineSequence()
        .filter { it.isNotBlank() && !it.startsWith("WDTT_PROGRESS|") }
        .takeLastLines(12).joinToString("\n").takeLast(3000)

private fun Sequence<String>.takeLastLines(count: Int): List<String> {
    val lines = ArrayDeque<String>()
    for (line in this) { if (lines.size == count) lines.removeFirst(); lines.addLast(line) }
    return lines.toList()
}

/** Explicit recovery for the old config-only, unmarked preparation failure; never delete it. */
internal fun archiveLegacyUpdatePreparationScript(paths: ServerUpdatePaths = ServerUpdatePaths()): String =
    serverUpdateShellContext(paths) + "\n" + """
    wdtt_lock
    wdtt_no_manual_owner
    wdtt_private_backup || exit 2
    wdtt_safe_tree "${'$'}BACKUP" && wdtt_safe_tree "${'$'}BACKUP/config" || exit 2
    [ ! -e "${'$'}BACKUP/state" ] && [ ! -L "${'$'}BACKUP/state" ] || exit 2
    unknown=${'$'}(find "${'$'}BACKUP" -mindepth 1 -maxdepth 1 ! -name config -print -quit)
    [ -z "${'$'}unknown" ] || exit 2
    wdtt_regular "${'$'}BINARY" && [ -x "${'$'}BINARY" ] && wdtt_regular "${'$'}UNIT" || exit 3
    wdtt_regular "${'$'}CONFIG/passwords.json" && [ -s "${'$'}CONFIG/passwords.json" ] || exit 3
    systemctl is-active --quiet wdtt || exit 3
    wdtt_quarantine
    echo WDTT_UPDATE_PREPARATION=archived
    """.trimIndent()

internal fun cleanupServerUpdateBackupScript(
    paths: ServerUpdatePaths = ServerUpdatePaths(),
    attemptId: String? = null,
    allowStopped: Boolean = false,
): String = serverUpdateShellContext(paths) + "\n" + """
    wdtt_lock
    wdtt_no_manual_owner
    ${attemptId?.let(::serverUpdateAttemptGuard).orEmpty()}
    probe=${'$'}( (${serverUpdateRollbackProbeScript(paths.backup)}) )
    printf '%s\n' "${'$'}probe" | grep -Eq '^WDTT_UPDATE_BACKUP_STATUS=(prepared_valid|committed_valid)$' || exit 2
    wdtt_regular "${'$'}BINARY" && [ -x "${'$'}BINARY" ] && wdtt_regular "${'$'}UNIT" || exit 3
    wdtt_regular "${'$'}CONFIG/passwords.json" && [ -s "${'$'}CONFIG/passwords.json" ] || exit 3
    ${if (allowStopped) """
    [ -f "${'$'}BACKUP/had_service" ] && [ ! -f "${'$'}BACKUP/was_active" ] || exit 3
    ! systemctl is-active --quiet wdtt || exit 3
    [ "${'$'}("${'$'}BINARY" --version)" = "$SERVER_UPDATE_TARGET_VERSION" ] || exit 3
    """.trimIndent() else "systemctl is-active --quiet wdtt || exit 3"}
    for path in "${'$'}BINARY" "${'$'}UNIT" "${'$'}CONFIG"; do sync -f "${'$'}path"; done
    if [ -f "${'$'}BACKUP/format" ]; then wdtt_update_phase committed; fi
    # Move atomically out of the recovery path first. Interruption during deletion
    # cannot turn a successfully committed update into an incomplete active backup.
    wdtt_discard_backup
    echo WDTT_UPDATE_CLEANUP=ok
""".trimIndent()

internal fun rollbackServerUpdateScript(
    paths: ServerUpdatePaths = ServerUpdatePaths(),
    attemptId: String? = null,
): String = serverUpdateShellContext(paths) + "\n" + """
    wdtt_lock
    wdtt_no_manual_owner
    ${attemptId?.let(::serverUpdateAttemptGuard).orEmpty()}
    probe=${'$'}( (${serverUpdateRollbackProbeScript(paths.backup)}) )
    printf '%s\n' "${'$'}probe" | grep -qx 'WDTT_UPDATE_BACKUP_STATUS=prepared_valid' || exit 2
    [ ! -L "${'$'}CONFIG" ] && [ ! -L "${'$'}BINARY" ] && [ ! -L "${'$'}UNIT" ] || exit 3
    wdtt_safe_tree "${'$'}BACKUP" || exit 3
    wdtt_mount_safety
    if [ -f "${'$'}BACKUP/format" ]; then wdtt_update_phase rolling_back; fi
    wdtt_stop_service || exit 3
    wdtt_cleanup_network || exit 3
    wdtt_rollback_new_input || exit 3
    if [ ! -f "${'$'}BACKUP/had_service" ] && [ -e "${'$'}UNIT" ]; then
      wdtt_regular "${'$'}UNIT" && grep -Fqx '# Managed by WDTT Plus Android deploy' "${'$'}UNIT" &&
        grep -Fqx '# WDTT deploy compatibility: 1' "${'$'}UNIT" || exit 3
      systemctl disable wdtt >/dev/null 2>&1 || exit 3
    fi
    if [ -f "${'$'}BACKUP/had_binary" ]; then
      replacement=${'$'}(mktemp "${'$'}{BINARY}.restore.XXXXXX")
      install -m 755 "${'$'}BACKUP/wdtt-server" "${'$'}replacement"
      cmp -s "${'$'}BACKUP/wdtt-server" "${'$'}replacement" || exit 3
      sync -f "${'$'}replacement"
      mv -f -- "${'$'}replacement" "${'$'}BINARY"
    else rm -f -- "${'$'}BINARY"; fi
    if [ -f "${'$'}BACKUP/had_service" ]; then
      replacement=${'$'}(mktemp "${'$'}{UNIT}.restore.XXXXXX")
      install -m 644 "${'$'}BACKUP/wdtt.service" "${'$'}replacement"
      cmp -s "${'$'}BACKUP/wdtt.service" "${'$'}replacement" || exit 3
      sync -f "${'$'}replacement"
      mv -f -- "${'$'}replacement" "${'$'}UNIT"
    else rm -f -- "${'$'}UNIT"; fi
    # The complete validated backup remains untouched until restoration and
    # service verification succeed, including after an interrupted copy.
    rm -rf -- "${'$'}CONFIG"
    if [ -f "${'$'}BACKUP/had_config" ]; then
      cp -a -- "${'$'}BACKUP/config" "${'$'}CONFIG"
      diff -qr -- "${'$'}BACKUP/config" "${'$'}CONFIG" >/dev/null || exit 3
    fi
    systemctl daemon-reload
    for path in "${'$'}BINARY" "${'$'}UNIT" "${'$'}CONFIG"; do
      [ ! -e "${'$'}path" ] || sync -f "${'$'}path"
    done
    if [ -f "${'$'}BACKUP/was_enabled" ]; then
      systemctl enable wdtt >/dev/null 2>&1
    elif [ -f "${'$'}BACKUP/had_service" ]; then
      systemctl disable wdtt >/dev/null 2>&1
    fi
    if [ -f "${'$'}BACKUP/was_active" ]; then
      systemctl restart wdtt
      sleep 2
      systemctl is-active --quiet wdtt || exit 3
    else
      ! systemctl is-active --quiet wdtt || exit 3
    fi
    for pair in 'had_binary' 'had_service' 'had_config'; do
      case "${'$'}pair" in had_binary) path="${'$'}BINARY" ;; had_service) path="${'$'}UNIT" ;; had_config) path="${'$'}CONFIG" ;; esac
      if [ -f "${'$'}BACKUP/${'$'}pair" ]; then
        [ -e "${'$'}path" ] && [ ! -L "${'$'}path" ] || exit 3
      else [ ! -e "${'$'}path" ] && [ ! -L "${'$'}path" ] || exit 3; fi
    done
    wdtt_discard_backup
    echo WDTT_ROLLBACK=ok
""".trimIndent()
