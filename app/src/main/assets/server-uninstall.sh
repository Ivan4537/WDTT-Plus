#!/bin/bash
# Executed by Android with the shared management lock and bounded probe functions.
# This file is deliberately not a standalone destructive command.
set -euo pipefail
umask 077
declare -F wdtt_uninstall_owner_probe >/dev/null
declare -F wdtt_uninstall_inspect >/dev/null
: "${WDTT_UNINSTALL_ROOT?}" "${WDTT_UNINSTALL_MODE?}"
case "$WDTT_UNINSTALL_MODE" in all|preserve) ;; *) exit 2;; esac
ROOT="$WDTT_UNINSTALL_ROOT"
CONFIG="$ROOT/etc/wdtt"
BINARY="$ROOT/usr/local/bin/wdtt-server"
UNIT="$ROOT/etc/systemd/system/wdtt.service"
RUNTIME="$ROOT/run/wdtt"
SYSCTL="$ROOT/etc/sysctl.d/99-wdtt.conf"

wdtt_remove_error() { printf 'error: %s\n' "$1" >&2; exit 2; }
wdtt_remove_progress() { printf 'WDTT_PROGRESS|%s|%s\n' "$1" "$2"; }
wdtt_remove_present() { [ -e "$1" ] || [ -L "$1" ]; }
wdtt_remove_regular() {
    [ -f "$1" ] && [ ! -L "$1" ] && [ "$(stat -c %h "$1")" = 1 ] &&
        [ "$(stat -c %u "$1")" = "$(id -u)" ]
}
wdtt_remove_flag() { grep -Fqx "$2=1" <<< "$1"; }

wdtt_remove_progress 0.12 'Проверяю владельца установки…'
owner_probe="$(wdtt_uninstall_owner_probe)"
# Repeating a completed removal is a read-only success, not an ownership error.
# Network rules are still inspected below before accepting this state.
already_absent=0
if [ "$WDTT_UNINSTALL_MODE" = all ] &&
   grep -Fqx 'WDTT_INSTALL_TRACE=0' <<< "$owner_probe"; then
    already_absent=1
fi
! wdtt_remove_flag "$owner_probe" WDTT_STANDALONE_MANAGED ||
    wdtt_remove_error 'Установка принадлежит отдельному установщику. Используйте его средства управления.'
for path in "$ROOT/var/lib/wdtt-server-installer/ownership" "$ROOT/var/lib/wdtt-server-installer/transaction"; do
    ! wdtt_remove_present "$path" || wdtt_remove_error 'Не подтверждено право Android на удаление этой установки.'
done
if wdtt_remove_present "$UNIT"; then
    wdtt_remove_regular "$UNIT" &&
        grep -Fqx '# Managed by WDTT Plus Android deploy' "$UNIT" &&
        grep -Fqx '# WDTT deploy compatibility: 1' "$UNIT" &&
        grep -Eq '^ExecStart=/usr/local/bin/wdtt-server([[:space:]]|$)' "$UNIT" &&
        grep -Eq '(^|[[:space:]])-config-dir[[:space:]]+/etc/wdtt([[:space:]]|$)' "$UNIT" ||
        wdtt_remove_error 'Владелец службы не подтверждён. Удаление остановлено.'
elif [ "$already_absent" = 0 ] && ! wdtt_remove_flag "$owner_probe" WDTT_ANDROID_DATA_PRESERVED; then
    wdtt_remove_error 'Не подтверждена Android-установка или сохранённые ею данные.'
fi
for path in "$BINARY" "$SYSCTL"; do
    ! wdtt_remove_present "$path" || wdtt_remove_regular "$path" ||
        wdtt_remove_error 'Обнаружен небезопасный файл установки. Данные не удалены.'
done
for path in "$CONFIG/passwords.json" "$CONFIG/wg-keys.dat"; do
    ! wdtt_remove_present "$path" || wdtt_remove_regular "$path" ||
        wdtt_remove_error 'Небезопасный файл данных TARVIS.'
done
for path in "$ROOT/lib/systemd/system/wdtt.service" "$ROOT/run/systemd/system/wdtt.service"; do
    ! wdtt_remove_present "$path" || wdtt_remove_error 'Обнаружена другая служба TARVIS. Удаление остановлено.'
done
if wdtt_remove_present "$CONFIG"; then
    [ -d "$CONFIG" ] && [ ! -L "$CONFIG" ] && [ "$(stat -c %u "$CONFIG")" = "$(id -u)" ] ||
        wdtt_remove_error 'Небезопасный каталог конфигурации.'
    # Preserve mode never walks or changes operator files. Full removal uses
    # rm's no-follow semantics; a link inside this directory is unlinked,
    # without accessing its target.
fi
if [ "$WDTT_UNINSTALL_MODE" = all ] && wdtt_remove_present "$CONFIG"; then
    mounts="$(findmnt -rn -o TARGET)"
    ! printf '%s\n' "$mounts" | awk -v path="$CONFIG" '$0==path || index($0,path "/")==1 {found=1} END {exit !found}' ||
        wdtt_remove_error 'В каталоге конфигурации обнаружена отдельная файловая система.'
fi
if [ "$WDTT_UNINSTALL_MODE" = preserve ]; then
    wdtt_remove_regular "$CONFIG/passwords.json" && wdtt_remove_regular "$CONFIG/wg-keys.dat" ||
        wdtt_remove_error 'Нет полного комплекта данных для сохранения.'
fi

# A shared executable must not be removed while another service is using it.
# Never use pkill by executable name: a custom instance may have the same name.
main_pid=0
if wdtt_remove_present "$UNIT"; then
    main_pid="$(systemctl show wdtt -p MainPID --value)"
fi
[[ "$main_pid" =~ ^[0-9]+$ ]] || wdtt_remove_error 'Не удалось определить процесс службы.'
wdtt_remove_check_processes() {
    local proc executable command_line
    for proc in "$ROOT"/proc/[0-9]*; do
        [ -d "$proc" ] || continue
        executable="$(readlink "$proc/exe" 2>/dev/null)" || continue
        case "$executable" in "$BINARY"|"$BINARY (deleted)") ;;
            *) continue;; esac
        command_line="$(tr '\0' '\n' <"$proc/cmdline")"
        [ "$1" = before ] && [ "${proc##*/}" = "$main_pid" ] &&
            printf '%s\n' "$command_line" | awk -v config="$CONFIG" 'previous=="-config-dir" && $0==config {found=1} {previous=$0} END {exit !found}' ||
            wdtt_remove_error 'Бинарник используется другим процессом или служба ещё работает.'
    done
}
wdtt_remove_check_processes before

# Query failures are failures, not proof of absence. Owned comments are exact.
wdtt_remove_firewall_snapshot() {
    if command -v iptables-save >/dev/null 2>&1; then
        iptables-save || wdtt_remove_error 'Не удалось прочитать правила iptables.'
    elif ! command -v nft >/dev/null 2>&1; then
        wdtt_remove_error 'Нет средств для проверки firewall.'
    fi
}
firewall_before="$(wdtt_remove_firewall_snapshot)"
legacy_before="$(printf '%s\n' "$firewall_before" | awk '/--comment "?(WDTT_MANAGED|WDTT_MIRRORED|WDTT_MIRRORED_OWNED)"?([[:space:]]|$)/ {n++} END {print n+0}')"
network_before=0
if command -v nft >/dev/null 2>&1; then
    tables_before="$(nft list tables)" || wdtt_remove_error 'Не удалось проверить nftables.'
    if grep -Eq '^table (ip|inet) wdtt(_mangle)?$' <<< "$tables_before"; then network_before=1; fi
fi
if [ "$already_absent" = 1 ]; then
    # Without the original ownership journal, names/comments alone cannot
    # authorize deleting historical rules or whole nftables tables.
    if wdtt_remove_present "$RUNTIME"; then
        [ -d "$RUNTIME" ] && [ ! -L "$RUNTIME" ] && [ "$(stat -c %u "$RUNTIME")" = "$(id -u)" ] &&
            rmdir -- "$RUNTIME" || wdtt_remove_error 'В служебном каталоге остались неизвестные объекты.'
    fi
    printf 'WDTT_UNINSTALL_LEGACY_RULES=%s\n' "$legacy_before"
    remaining="$(wdtt_uninstall_inspect)"
    installer_state=0
    wdtt_remove_flag "$remaining" INSTALLER_STATE && installer_state=1
    printf 'WDTT_UNINSTALL_INSTALLER_STATE=%s\nWDTT_UNINSTALL_NETWORK_REMAINS=%s\nWDTT_UNINSTALL_RESULT=removed\n' "$installer_state" "$(if wdtt_remove_present "$SYSCTL" || [ "$legacy_before" -gt 0 ] || [ "$network_before" = 1 ]; then echo 1; else echo 0; fi)"
    exit 0
fi
# Prove that a complete private snapshot fits before stopping the service.
for tool in cp cmp diff sha256sum find sort xargs stat mktemp du df awk; do
    command -v "$tool" >/dev/null || wdtt_remove_error "Для страховочной копии требуется $tool."
done
required=32768
for path in "$CONFIG" "$BINARY" "$UNIT" "$SYSCTL"; do
    if wdtt_remove_present "$path"; then
        size="$(du -sk -- "$path" | awk '{print $1}')"
        [[ "$size" =~ ^[0-9]+$ ]] || exit 2
        required=$((required + size))
    fi
done
available="$(df -Pk -- "$ROOT/var/tmp" | awk 'NR==2 {print $4}')"
[[ "$available" =~ ^[0-9]+$ ]] && [ "$available" -ge "$required" ] ||
    wdtt_remove_error 'Недостаточно места для страховочной копии. Удаление не начато.'
was_active=0
systemctl is-active --quiet wdtt && was_active=1
was_enabled=0
systemctl is-enabled --quiet wdtt && was_enabled=1
backup_ready=0
wdtt_remove_backup_exit() {
    status=$?
    trap - EXIT HUP INT TERM
    if [ "$backup_ready" = 0 ]; then
        if [ "$was_enabled" = 1 ]; then systemctl enable wdtt >/dev/null 2>&1 || true; fi
        if [ "$was_active" = 1 ]; then systemctl start wdtt >/dev/null 2>&1 || true; fi
    fi
    exit "$status"
}
trap wdtt_remove_backup_exit EXIT
trap 'exit 129' HUP
trap 'exit 130' INT
trap 'exit 143' TERM
wdtt_remove_progress 0.22 'Останавливаю службу…'
if wdtt_remove_present "$UNIT"; then
    systemctl stop wdtt || wdtt_remove_error 'Не удалось остановить службу.'
    systemctl disable wdtt || wdtt_remove_error 'Не удалось отключить автозапуск службы.'
fi
active="$(systemctl is-active wdtt 2>/dev/null)" || {
    case "$active" in inactive|failed|unknown) ;; *) wdtt_remove_error 'Состояние службы не подтверждено.';; esac
}
case "$active" in inactive|failed|unknown) ;; *) wdtt_remove_error 'Служба ещё работает.';; esac
wdtt_remove_check_processes after

wdtt_remove_progress 0.40 'Сохраняю страховочную копию…'
archive="$(mktemp -d "$ROOT/var/tmp/wdtt-plus-uninstall-backup.XXXXXXXX")"
for pair in config binary unit sysctl; do
    case "$pair" in config) path="$CONFIG";; binary) path="$BINARY";; unit) path="$UNIT";; sysctl) path="$SYSCTL";; esac
    if wdtt_remove_present "$path"; then
        cp -a -- "$path" "$archive/$pair"
        if [ -d "$path" ]; then diff -qr --no-dereference -- "$path" "$archive/$pair" >/dev/null;
        else cmp -s -- "$path" "$archive/$pair"; fi
    fi
done
(cd "$archive"; find . -type f ! -path ./checksums -print0 | LC_ALL=C sort -z | xargs -0 -r sha256sum -- > checksums)
backup_ready=1
trap - EXIT HUP INT TERM
printf 'WDTT_UNINSTALL_BACKUP=%s\n' "$archive"
wdtt_remove_progress 0.48 'Восстанавливаю подтверждённые сетевые изменения…'
if wdtt_remove_present "$CONFIG/.network-state.json"; then
    wdtt_remove_regular "$BINARY" && [ -x "$BINARY" ] || wdtt_remove_error 'Нет бинарника для проверки сетевого журнала.'
    "$BINARY" -config-dir "$CONFIG" -network-cleanup || wdtt_remove_error 'Сетевой откат не завершён. Копия и файлы сохранены.'
fi
# Historical comments and table names are informational, not an ownership proof.
# The daemon has already removed the changes recorded in its protected journal.
firewall_after="$(wdtt_remove_firewall_snapshot)"
legacy_after="$(printf '%s\n' "$firewall_after" | awk '/--comment "?(WDTT_MANAGED|WDTT_MIRRORED|WDTT_MIRRORED_OWNED)"?([[:space:]]|$)/ {n++} END {print n+0}')"
network_remains=0
[ "$legacy_after" = 0 ] || network_remains=1
if command -v nft >/dev/null 2>&1; then
    tables="$(nft list tables)" || wdtt_remove_error 'Не удалось проверить nftables.'
    if grep -Eq '^table (ip|inet) wdtt(_mangle)?$' <<< "$tables"; then network_remains=1; fi
fi
wdtt_remove_present "$SYSCTL" && network_remains=1
wdtt_remove_progress 0.72 'Удаляю серверную часть…'
links="$(ip -o link show)" || wdtt_remove_error 'Не удалось проверить VPN-интерфейс.'
if grep -Eq '^[0-9]+: wdtt0([:@]|$)' <<< "$links"; then
    wdtt_remove_error 'Принадлежность оставшегося wdtt0 не подтверждена. Интерфейс и файлы сохранены.'
fi
if wdtt_remove_present "$RUNTIME"; then
    [ -d "$RUNTIME" ] && [ ! -L "$RUNTIME" ] && [ "$(stat -c %u "$RUNTIME")" = "$(id -u)" ] ||
        wdtt_remove_error 'Небезопасный служебный каталог.'
    if wdtt_remove_present "$RUNTIME/admin.sock"; then
        [ -S "$RUNTIME/admin.sock" ] && [ ! -L "$RUNTIME/admin.sock" ] ||
            wdtt_remove_error 'Вместо сокета управления обнаружен посторонний объект.'
        rm -- "$RUNTIME/admin.sock"
    fi
    rmdir -- "$RUNTIME" || wdtt_remove_error 'В служебном каталоге остались неизвестные файлы.'
fi

# Do not reapply every sysctl on the host or disable shared IPv4 forwarding.
if [ "$WDTT_UNINSTALL_MODE" = preserve ]; then
    chmod 700 "$CONFIG"
    chmod 600 "$CONFIG/passwords.json" "$CONFIG/wg-keys.dat"
    marker_stage="$(mktemp "$CONFIG/.android-deploy-preserved.XXXXXXXX")"
    printf '%s\n' 'Preserved by WDTT Plus Android deploy' >"$marker_stage"
    chmod 600 "$marker_stage"
    mv -fT -- "$marker_stage" "$CONFIG/.android-deploy-preserved"
else
    if wdtt_remove_present "$CONFIG"; then rm -rf --one-file-system -- "$CONFIG"; fi
    log="$ROOT/var/log/wdtt-install.log"
    if wdtt_remove_present "$log"; then
        wdtt_remove_regular "$log" || wdtt_remove_error 'Небезопасный файл журнала установки.'
        rm -- "$log"
    fi
fi
rm -f -- "$BINARY"
# Keep the marked unit until every other mutation succeeds: a retry can still
# identify an interrupted, partially removed Android installation.
rm -f -- "$UNIT"
systemctl daemon-reload || wdtt_remove_error 'Не удалось обновить состояние служб.'

wdtt_remove_progress 0.94 'Повторно проверяю сервер…'
final_probe="$(wdtt_uninstall_inspect)"
for flag in SERVICE SERVICE_ALTERNATE BINARY INTERFACE RUNTIME_SOCKET; do
    grep -Fqx "$flag=0" <<< "$final_probe" ||
        wdtt_remove_error 'После удаления остались объекты установки. Откройте проверку сервера.'
done
case "$WDTT_UNINSTALL_MODE" in
    preserve)
        for flag in CONFIG_DIR ACCESS_DB WG_KEYS WDTT_ANDROID_DATA_PRESERVED; do
            grep -Fqx "$flag=1" <<< "$final_probe" ||
                wdtt_remove_error 'Не подтверждена сохранность данных.'
        done
        result=preserved;;
    all)
        for flag in CONFIG_DIR ACCESS_DB WG_KEYS; do
            grep -Fqx "$flag=0" <<< "$final_probe" ||
                wdtt_remove_error 'После удаления остались данные TARVIS.'
        done
        result=removed;;
esac
installer_state=0
if grep -Fqx 'INSTALLER_STATE=1' <<< "$final_probe"; then installer_state=1; fi
printf 'WDTT_UNINSTALL_INSTALLER_STATE=%s\nWDTT_UNINSTALL_NETWORK_REMAINS=%s\n' "$installer_state" "$network_remains"
printf 'WDTT_UNINSTALL_LEGACY_RULES=%s\n' "$legacy_after"
printf 'WDTT_UNINSTALL_RESULT=%s\n' "$result"
wdtt_remove_progress 1.0 'Проверка завершена'
