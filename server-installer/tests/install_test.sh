#!/usr/bin/env bash

set -Eeuo pipefail
IFS=$'\n\t'
# Assertions use a decimal point; the caller's Russian numeric locale may use a comma.
export LC_ALL=C.UTF-8

readonly TEST_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
readonly INSTALLER="$(cd "$TEST_DIR/.." && pwd)/install.sh"
readonly REPOSITORY_ROOT="$(cd "$TEST_DIR/../.." && pwd)"
source "$REPOSITORY_ROOT/server-installer/compatibility-contract.env"
readonly TEST_INSTALLER_VERSION="$("$INSTALLER" --version)"

declare -a SANDBOXES=()
TESTS_RUN=0
NEW_SANDBOX=""

cleanup() {
    local sandbox
    for sandbox in "${SANDBOXES[@]}"; do
        [[ "$sandbox" == /tmp/* && "$sandbox" != "/tmp/" ]] || continue
        rm -rf -- "$sandbox"
    done
}
trap cleanup EXIT

fail() {
    printf 'FAIL: %s\n' "$*" >&2
    exit 1
}

pass() {
    TESTS_RUN=$((TESTS_RUN + 1))
    printf 'ok %d - %s\n' "$TESTS_RUN" "$1"
}

new_sandbox() {
    NEW_SANDBOX="$(mktemp -d /tmp/wdtt-installer-test.XXXXXX)"
    SANDBOXES+=("$NEW_SANDBOX")
}

make_fake_binary() {
    local target="$1"
    local build_id="$2"
    local reported_version="${3:-$WDTT_SERVER_VERSION}"
    cat >"$target" <<EOF
#!/usr/bin/env bash
if [[ "\${1:-}" == "--version" ]]; then
    printf '%s\n' "$reported_version"
    exit 0
fi
if [[ "\${1:-}" == "--build-id" ]]; then
    printf '%s\n' "$build_id"
    exit 0
fi
exit 0
EOF
    chmod 0755 "$target"
}

make_config() {
    local target="$1"
    local password="$2"
    cat >"$target" <<EOF
{
  "main_password": "$password",
  "admin_id": "",
  "bot_token": "",
  "dns": "1.1.1.1",
  "max_passwords": 50,
  "default_ports": "56000,56001,9000",
  "passwords": {},
  "devices": {}
}
EOF
    chmod 0600 "$target"
}

make_config_with_settings() {
    local target="$1"
    local password="$2"
    local dns="$3"
    local max_passwords="$4"
    local ports="$5"
    cat >"$target" <<EOF
{
  "main_password": "$password",
  "admin_id": "",
  "bot_token": "",
  "dns": "$dns",
  "max_passwords": $max_passwords,
  "default_ports": "$ports",
  "passwords": {},
  "devices": {}
}
EOF
    chmod 0600 "$target"
}

make_android_deploy_install() {
    local root="$1"
    local binary="$2"
    local password="$3"
    mkdir -p "$root/usr/local/bin" "$root/etc/systemd/system" "$root/etc/wdtt"
    chmod 0755 "$root/etc/wdtt"
    install -m 0755 "$binary" "$root/usr/local/bin/wdtt-server"
    make_config "$root/etc/wdtt/passwords.json" "$password"
    printf '%s\n%s\n%s\n%s\n' \
        'AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=' \
        'AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=' \
        'AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=' \
        'AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=' \
        >"$root/etc/wdtt/wg-keys.dat"
    chmod 0600 "$root/etc/wdtt/wg-keys.dat"
    printf 'legacy server log\n' >"$root/etc/wdtt/server.log"
    chmod 0644 "$root/etc/wdtt/server.log"
    cat >"$root/etc/systemd/system/wdtt.service" <<'EOF'
# Managed by WDTT Plus Android deploy
# WDTT deploy compatibility: 1
[Service]
ExecStart=/usr/local/bin/wdtt-server -listen 0.0.0.0:56000 -wg-port 56001 -config-dir /etc/wdtt -max-workers-per-access 0 -max-handshakes 32 -handshake-rate 24 -max-client-mbps 0 -wg-backend auto
EOF
    chmod 0644 "$root/etc/systemd/system/wdtt.service"
}

make_preserved_android_data() {
    local root="$1"
    local password="$2"
    local dns="${3:-1.1.1.1}"
    local max_passwords="${4:-50}"
    local ports="${5:-56000,56001,9000}"
    mkdir -p "$root/etc/wdtt"
    chmod 0700 "$root/etc/wdtt"
    make_config_with_settings \
        "$root/etc/wdtt/passwords.json" "$password" "$dns" "$max_passwords" "$ports"
    printf '%s\n%s\n%s\n%s\n' \
        'AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=' \
        'AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=' \
        'AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=' \
        'AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=' \
        >"$root/etc/wdtt/wg-keys.dat"
    chmod 0600 "$root/etc/wdtt/wg-keys.dat"
    printf '%s\n' 'preserved operator setting' >"$root/etc/wdtt/operator-state"
    chmod 0600 "$root/etc/wdtt/operator-state"
    printf '%s\n' 'Preserved by WDTT Plus Android deploy' \
        >"$root/etc/wdtt/.android-deploy-preserved"
    chmod 0600 "$root/etc/wdtt/.android-deploy-preserved"
}

run_installer() {
    local root="$1"
    shift
    WDTT_INSTALLER_TEST_MODE=1 \
        WDTT_INSTALLER_TEST_ROOT="$root" \
        "$INSTALLER" "$@"
}

expect_failure() {
    local output_file="$1"
    shift
    if "$@" >"$output_file" 2>&1; then
        fail "команда неожиданно завершилась успешно"
    fi
}

test_help_and_syntax() {
    local output
    output="$(mktemp /tmp/wdtt-installer-menu.XXXXXX)"
    bash -n "$INSTALLER"
    "$INSTALLER" --help >"$output"
    [[ "$TEST_INSTALLER_VERSION" =~ ^0\.[0-9]+\.[0-9]+$ ]] ||
        fail "команда --version вернула неожиданный результат"
    ! grep -Fq "install.sh start" "$output" ||
        fail "справка показывает alias start как отдельный основной сценарий"
    grep -Fq "start       То же самое, что wizard. Оставлен для старых инструкций." "$output" ||
        fail "справка не поясняет совместимый alias start"
    grep -Fq "install.sh [menu]" "$output" ||
        fail "справка не показывает меню как действие по умолчанию"
    grep -Fq "install.sh handoff-android [--dry-run] [--yes]" "$output" ||
        fail "справка не показывает безопасную передачу Android-деплою"
    expect_failure "$output" "$INSTALLER"
    grep -Fq "Главное меню требует интерактивный терминал" "$output" ||
        fail "запуск меню без терминала не дал понятную ошибку"
    if grep -Fq -- '--arg main_password' "$INSTALLER"; then
        fail "главный пароль передаётся дочернему процессу через argv"
    fi
    grep -Fq -- '--request-stdin' "$INSTALLER" ||
        fail "управление клиентами не использует закрытый admin-запрос через stdin"
    grep -Fq "5 · Управление клиентами" "$INSTALLER" ||
        fail "главное меню не показывает управление клиентами"
    printf '%s\n' 'UNCONN 0 0 *:56000 *:*' |
        awk '{print $4}' |
        grep -Eq '(^|:)56000$' ||
        fail "формат ss не позволяет проверить локальный UDP-порт"
    pass "синтаксис и справка"
}

test_large_disk_value_is_checked_without_awk_overflow() {
    local sandbox root binary config fake_bin output
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/wdtt-server"
    config="$sandbox/initial.json"
    fake_bin="$sandbox/fake-bin"
    output="$sandbox/check.out"
    mkdir -p "$root" "$fake_bin"
    make_fake_binary "$binary" "large-disk"
    make_config "$config" "SafeOwnerPassword42"
    cat >"$fake_bin/df" <<'EOF'
#!/usr/bin/env bash
printf '%s\n' \
    'Filesystem 1024-blocks Used Available Capacity Mounted on' \
    '/dev/test 1000000000000000000 1 999999999999999999 1% /'
EOF
    chmod 0755 "$fake_bin/df"

    PATH="$fake_bin:$PATH" run_installer "$root" check \
        --binary "$binary" --config "$config" >"$output"
    ! grep -Fq "Не удалось проверить свободное место" "$output" ||
        fail "большое целое значение df ошибочно отклонено"
    ! grep -Fq '{print $4 * 1024}' "$INSTALLER" ||
        fail "проверка диска по-прежнему умножает значение внутри awk"
    pass "большой объём диска проверяется без переполнения awk"
}

test_menu_stays_open_after_failed_doctor() {
    command -v script >/dev/null ||
        fail "утилита script нужна для проверки интерактивного меню"
    local sandbox root output clean count status
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    output="$sandbox/menu.out"
    clean="$sandbox/menu.clean"
    mkdir -p "$root/etc/wdtt"
    printf 'foreign\n' >"$root/etc/wdtt/foreign-marker"

    set +e
    printf '22x0' |
        WDTT_INSTALLER_TEST_MODE=1 \
        WDTT_INSTALLER_TEST_ROOT="$root" \
        script -qfec "$INSTALLER" "$output" >/dev/null 2>&1
    status=$?
    set -e
    (( status == 0 )) ||
        fail "меню завершилось с ошибкой после неуспешного doctor"

    tr -d '\r' <"$output" >"$clean"
    grep -Fq "✗ состояние установки: неизвестная или вручную изменённая установка" "$clean" ||
        fail "doctor не показал ошибку неизвестной установки"
    grep -Fq "✗ Действие завершилось с ошибкой, код 1." "$clean" ||
        fail "меню не показало код ошибки вложенной диагностики"
    ! grep -Fq "✓ Действие завершено." "$clean" ||
        fail "меню добавило лишний успешный хвост к экрану просмотра"
    count="$(grep -F "Проверки и состояние" "$clean" | wc -l | tr -d ' ')"
    (( count >= 2 )) ||
        fail "после ошибки doctor меню не вернулось в раздел проверок"
    grep -Fq "Н · Назад" "$clean" ||
        fail "меню не показывает русскую клавишу возврата"
    ! grep -Fq "B · Назад" "$clean" ||
        fail "меню всё ещё показывает английскую клавишу возврата"
    pass "меню остаётся открытым после диагностик с ошибками"
}

test_menu_firewall_settings_are_russian() {
    command -v script >/dev/null ||
        fail "утилита script нужна для проверки интерактивного меню"
    local sandbox root output clean
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    output="$sandbox/menu-firewall.out"
    clean="$sandbox/menu-firewall.clean"
    mkdir -p "$root"

    set +e
    set +o pipefail
    printf '36\n' |
        WDTT_INSTALLER_TEST_MODE=1 \
        WDTT_INSTALLER_TEST_ROOT="$root" \
        timeout 5s script -qfec "$INSTALLER" "$output" >/dev/null 2>&1
    local status=$?
    set -o pipefail
    set -e
    (( status == 0 || status == 124 )) ||
        fail "проверка меню межсетевого экрана завершилась неожиданным кодом $status"

    tr -d '\r' <"$output" >"$clean"
    grep -Fq "6 · Настроить межсетевой экран" "$clean" ||
        fail "пункт меню firewall не русифицирован"
    grep -Fq "Поведение межсетевого экрана:" "$clean" ||
        fail "экран настройки firewall не русифицирован"
    ! grep -Fq "ask" "$clean" ||
        fail "интерактивное меню межсетевого экрана показывает английский alias ask"
    ! grep -Fq "none" "$clean" ||
        fail "интерактивное меню межсетевого экрана показывает английский alias none"
    ! grep -Fq "open" "$clean" ||
        fail "интерактивное меню межсетевого экрана показывает английский alias open"
    grep -Fq "✓ Поведение межсетевого экрана сохранено для текущего запуска меню." "$clean" ||
        fail "подтверждение настройки firewall не русифицировано"
    ! grep -Fq "Firewall:" "$clean" ||
        fail "в меню остался английский prompt Firewall"
    pass "настройка межсетевого экрана в меню русифицирована"
}

test_menu_russian_back_key_works() {
    command -v script >/dev/null ||
        fail "утилита script нужна для проверки интерактивного меню"
    local sandbox root output clean status count
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    output="$sandbox/menu-back.out"
    clean="$sandbox/menu-back.clean"
    mkdir -p "$root"

    set +e
    set +o pipefail
    printf '2\nн\n0\n' |
        LC_ALL=C \
        WDTT_INSTALLER_TEST_MODE=1 \
        WDTT_INSTALLER_TEST_ROOT="$root" \
        timeout 5s script -qfec "$INSTALLER" "$output" >/dev/null 2>&1
    status=$?
    set -o pipefail
    set -e
    (( status == 0 )) ||
        fail "русская клавиша Назад не вернула в главное меню, код $status"

    tr -d '\r' <"$output" >"$clean"
    grep -Fq "Н · Назад" "$clean" ||
        fail "меню не показывает русскую кнопку Назад"
    count="$(grep -F "Главное меню" "$clean" | wc -l | tr -d ' ')"
    (( count >= 2 )) ||
        fail "после русской клавиши Назад главное меню не появилось повторно"
    pass "русская клавиша Назад возвращает в родительское меню"
}

test_single_latin_y_is_not_yes_confirmation() {
    grep -Fq '""|д|да|yes) return 0' "$INSTALLER" ||
        fail "ответ по умолчанию да не содержит ожидаемые безопасные варианты"
    grep -Fq 'д|да|yes) return 0' "$INSTALLER" ||
        fail "ответ по умолчанию нет не содержит ожидаемые безопасные варианты"
    grep -Fq 'н|нет|no) return 1' "$INSTALLER" ||
        fail "отказ не содержит ожидаемые безопасные варианты"
    ! grep -Fq 'y|yes|д|да) return 0' "$INSTALLER" ||
        fail "одиночная латинская y всё ещё считается согласием"
    ! grep -Fq 'n|no|н|нет)' "$INSTALLER" ||
        fail "одиночная латинская n всё ещё считается отказом"
    grep -Fq 'Одиночные латинские y/n не принимаются' "$INSTALLER" ||
        fail "нет явного предупреждения о латинских y/n"
    pass "одиночная латинская y не считается согласием"
}

test_deploy_compatibility_contract() {
    bash "$TEST_DIR/compatibility_test.sh" >/dev/null ||
        fail "контракт Android-деплоя и standalone-установщика расходится"
    pass "контракт Android-деплоя и standalone-установщика совпадает"
}

test_wizard_on_android_deploy_is_guidance_not_failure() {
    command -v script >/dev/null ||
        fail "утилита script нужна для проверки интерактивного мастера"
    local sandbox root old_binary output clean status
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    old_binary="$sandbox/android-server"
    output="$sandbox/wizard-android.out"
    clean="$sandbox/wizard-android.clean"
    mkdir -p "$root"
    make_fake_binary "$old_binary" "android-old"
    make_android_deploy_install "$root" "$old_binary" "SafeOwnerPassword42"

    set +e
    set +o pipefail
    WDTT_INSTALLER_TEST_MODE=1 \
        WDTT_INSTALLER_TEST_ROOT="$root" \
        timeout 5s script -qfec "$INSTALLER wizard" "$output" >/dev/null 2>&1
    status=$?
    set -o pipefail
    set -e
    (( status == 0 )) ||
        fail "мастер на Android-деплое завершился ошибкой $status"

    tr -d '\r' <"$output" >"$clean"
    grep -Fq "На сервере уже обнаружен совместимый Android-деплой." "$clean" ||
        fail "мастер не объяснил найденный Android-деплой"
    grep -Fq "✓ Совместимость подтверждена: контракт 1, wdtt-server $WDTT_SERVER_VERSION." "$clean" ||
        fail "мастер не показал краткую совместимость"
    grep -Fq "Сейчас изменений на сервере не выполнено." "$clean" ||
        fail "мастер не подтвердил отсутствие изменений"
    ! grep -Fq "Что будет использоваться на сервере:" "$clean" ||
        fail "мастер Android-деплоя показывает лишний список путей"
    ! grep -Fq "Для обычной ручной установки запустите мастер" "$clean" ||
        fail "мастер Android-деплоя показывает лишнюю инструкцию чистой установки"
    ! grep -Fq "Ошибка:" "$clean" ||
        fail "мастер Android-деплоя ошибочно помечает безопасную остановку как ошибку"
    ! grep -Fq "firewall" "$clean" ||
        fail "мастер Android-деплоя содержит английское слово firewall"
    pass "мастер на Android-деплое показывает понятное направление без ошибки"
}

test_rejects_open_config_permissions() {
    local sandbox root binary config output
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/wdtt-server"
    config="$sandbox/initial.json"
    output="$sandbox/output"
    mkdir -p "$root"
    make_fake_binary "$binary" "11"
    make_config "$config" "SafeOwnerPassword42"
    chmod 0644 "$config"

    expect_failure "$output" run_installer "$root" check --binary "$binary" --config "$config"
    grep -Fq "chmod 600" "$output" || fail "нет понятной ошибки о правах"
    pass "отклоняется конфигурация с открытыми правами"
}

test_dry_run_does_not_write() {
    local sandbox root binary config
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/wdtt-server"
    config="$sandbox/initial.json"
    mkdir -p "$root"
    make_fake_binary "$binary" "11"
    make_config "$config" "SafeOwnerPassword42"

    run_installer "$root" install --binary "$binary" --config "$config" --dry-run >/dev/null
    [[ ! -e "$root/usr/local/bin/wdtt-server" ]] || fail "dry-run записал бинарник"
    [[ ! -e "$root/etc/systemd/system/wdtt.service" ]] || fail "dry-run записал unit"
    pass "dry-run не изменяет файловую систему"
}

test_first_install_keeps_secrets_out_of_unit() {
    local sandbox root binary config output secret
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/wdtt-server"
    config="$sandbox/initial.json"
    output="$sandbox/output"
    secret="SafeOwnerPassword42"
    mkdir -p "$root"
    make_fake_binary "$binary" "11"
    make_config "$config" "$secret"

    run_installer "$root" install --binary "$binary" --config "$config" --yes >"$output"

    [[ -x "$root/usr/local/bin/wdtt-server" ]] || fail "бинарник не установлен"
    [[ -f "$root/etc/systemd/system/wdtt.service" ]] || fail "unit не установлен"
    [[ -f "$root/etc/wdtt/passwords.json" ]] || fail "база не установлена"
    [[ -x "$root/var/lib/wdtt-server-installer/network-runtime.sh" ]] ||
        fail "закрытый сетевой скрипт не установлен"
    [[ "$(stat -c '%a' "$root/var/lib/wdtt-server-installer/network-runtime.sh")" == "700" ]] ||
        fail "неверные права сетевого скрипта"
    grep -Fq "ExecStopPost=/var/lib/wdtt-server-installer/network-runtime.sh cleanup" \
        "$root/etc/systemd/system/wdtt.service" ||
        fail "unit не очищает сетевое состояние после остановки"
    grep -Fq -- "-network-cleanup" \
        "$root/var/lib/wdtt-server-installer/network-runtime.sh" ||
        fail "сетевой скрипт не использует журнал сети WDTT"
    grep -Fq -- "-dns 1.1.1.1" "$root/etc/systemd/system/wdtt.service" ||
        fail "unit не передаёт DNS серверу"
    [[ "$(stat -c '%a' "$root/etc/wdtt/passwords.json")" == "600" ]] ||
        fail "неверные права базы"
    grep -Fq "Managed by WDTT Plus standalone server installer" \
        "$root/etc/systemd/system/wdtt.service" || fail "нет метки владения"
    if grep -Fq "$secret" "$root/etc/systemd/system/wdtt.service" "$output"; then
        fail "секрет попал в unit или вывод"
    fi
    [[ "$(jq -r '.main_password' "$root/etc/wdtt/passwords.json")" == "$secret" ]] ||
        fail "пароль не перенесён в закрытую базу"
    pass "первая установка изолирует секреты"
}

test_owned_update_preserves_database() {
    local sandbox root binary config before
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/wdtt-server"
    config="$sandbox/initial.json"
    mkdir -p "$root"
    make_fake_binary "$binary" "11"
    make_config "$config" "SafeOwnerPassword42"

    run_installer "$root" install --binary "$binary" --config "$config" --yes >/dev/null
    before="$(sha256sum "$root/etc/wdtt/passwords.json" | awk '{print $1}')"
    make_fake_binary "$binary" "12"
    run_installer "$root" install --binary "$binary" --yes >/dev/null

    [[ "$("$root/usr/local/bin/wdtt-server" --build-id)" == "12" ]] ||
        fail "бинарник не обновлён"
    [[ "$(sha256sum "$root/etc/wdtt/passwords.json" | awk '{print $1}')" == "$before" ]] ||
        fail "обновление изменило базу"
    find "$root/var/lib/wdtt-server-installer/backups" -mindepth 1 -maxdepth 1 \
        -type d | grep -q . || fail "резервная копия не создана"
    pass "собственное обновление сохраняет базу"
}

test_refuses_foreign_install() {
    local sandbox root binary config output
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/wdtt-server"
    config="$sandbox/initial.json"
    output="$sandbox/output"
    mkdir -p "$root/etc/systemd/system"
    make_fake_binary "$binary" "11"
    make_config "$config" "SafeOwnerPassword42"
    printf '%s\n' "[Service]" >"$root/etc/systemd/system/wdtt.service"

    expect_failure "$output" run_installer "$root" install \
        --binary "$binary" --config "$config" --yes
    grep -Fq "Автоматическая перезапись запрещена" "$output" ||
        fail "нет отказа от неизвестной установки"
    pass "неизвестная установка не перезаписывается"
}

test_android_deploy_requires_explicit_adoption() {
    local sandbox root old_binary new_binary output before before_wg
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    old_binary="$sandbox/android-server"
    new_binary="$sandbox/standalone-server"
    output="$sandbox/output"
    mkdir -p "$root"
    make_fake_binary "$old_binary" "android-old"
    make_fake_binary "$new_binary" "standalone-new"
    make_android_deploy_install "$root" "$old_binary" "SafeOwnerPassword42"
    before="$(sha256sum "$root/etc/wdtt/passwords.json" | awk '{print $1}')"
    before_wg="$(sha256sum "$root/etc/wdtt/wg-keys.dat" | awk '{print $1}')"

    expect_failure "$output" run_installer "$root" install --binary "$new_binary" --yes
    grep -Fq "adopt-android" "$output" || fail "обычный install не потребовал явного принятия Android-установки"

    run_installer "$root" adopt-android --binary "$new_binary" --yes >/dev/null
    grep -Fq "Managed by WDTT Plus standalone server installer" \
        "$root/etc/systemd/system/wdtt.service" || fail "принятая Android-установка не получила standalone unit"
    [[ "$("$root/usr/local/bin/wdtt-server" --build-id)" == "standalone-new" ]] ||
        fail "после принятия не заменён бинарник"
    [[ "$(sha256sum "$root/etc/wdtt/passwords.json" | awk '{print $1}')" == "$before" ]] ||
        fail "принятие Android-установки изменило базу"
    [[ -f "$root/var/lib/wdtt-server-installer/ownership" ]] ||
        fail "после принятия нет метки владения"
    [[ "$(stat -c '%a' "$root/etc/wdtt")" == "700" ]] ||
        fail "принятие не ужесточило права каталога конфигурации"
    [[ "$(stat -c '%a' "$root/etc/wdtt/server.log")" == "600" ]] ||
        fail "принятие не ужесточило права файлов конфигурации"

    # После принятия обновления выполняются только самим ручным установщиком.
    make_fake_binary "$new_binary" "standalone-manual-update"
    run_installer "$root" install --binary "$new_binary" \
        --dtls-port 56000 --wg-port 56001 --client-port 9000 --dns 1.1.1.1 \
        --firewall none --yes >/dev/null
    [[ "$("$root/usr/local/bin/wdtt-server" --build-id)" == "standalone-manual-update" ]] ||
        fail "ручное обновление после принятия не заменило бинарник"
    [[ "$(sha256sum "$root/etc/wdtt/passwords.json" | awk '{print $1}')" == "$before" ]] ||
        fail "ручное обновление после принятия изменило базу"
    [[ "$(sha256sum "$root/etc/wdtt/wg-keys.dat" | awk '{print $1}')" == "$before_wg" ]] ||
        fail "ручное обновление после принятия изменило WireGuard-ключи"
    grep -Fqx "Managed by WDTT Plus standalone server installer" \
        "$root/var/lib/wdtt-server-installer/ownership" ||
        fail "ручное обновление утратило standalone-владение"
    pass "Android-установка принимается явно и затем обновляется ручным установщиком"
}

test_preserved_android_data_requires_explicit_adoption() {
    local sandbox root binary output database_before keys_before state_before
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/standalone-server"
    output="$sandbox/output"
    mkdir -p "$root"
    make_fake_binary "$binary" "standalone-from-preserved"
    make_preserved_android_data \
        "$root" "SafeOwnerPassword42" "9.9.9.9" 77 "56200,56201,9200"
    database_before="$(sha256sum "$root/etc/wdtt/passwords.json" | awk '{print $1}')"
    keys_before="$(sha256sum "$root/etc/wdtt/wg-keys.dat" | awk '{print $1}')"
    state_before="$(sha256sum "$root/etc/wdtt/operator-state" | awk '{print $1}')"

    run_installer "$root" check --binary "$binary" >"$output"
    grep -Fq "Обнаружены сохранённые Android-данные без установленной службы" "$output" ||
        fail "check не распознал сохранённые Android-данные"
    run_installer "$root" doctor >"$output"
    grep -Fq "Android сохранил данные без службы" "$output" ||
        fail "doctor не объяснил безопасное состояние сохранённых Android-данных"
    ! grep -Fq "✗ состояние установки" "$output" ||
        fail "doctor ошибочно считает сохранённые Android-данные повреждённой установкой"
    expect_failure "$output" run_installer "$root" install --binary "$binary" --yes
    grep -Fq "adopt-android" "$output" ||
        fail "обычный install не потребовал явного принятия сохранённых Android-данных"

    run_installer "$root" adopt-android --binary "$binary" --yes >/dev/null

    [[ "$("$root/usr/local/bin/wdtt-server" --build-id)" == "standalone-from-preserved" ]] ||
        fail "принятие сохранённых Android-данных не установило новый бинарник"
    grep -Fqx '# Managed by WDTT Plus standalone server installer' \
        "$root/etc/systemd/system/wdtt.service" ||
        fail "принятие сохранённых Android-данных не установило standalone unit"
    grep -Fq -- '-listen 0.0.0.0:56200 -wg-port 56201' \
        "$root/etc/systemd/system/wdtt.service" ||
        fail "принятие сохранённых Android-данных не восстановило DTLS/WireGuard-порты из базы"
    grep -Fq -- '-dns 9.9.9.9' "$root/etc/systemd/system/wdtt.service" ||
        fail "принятие сохранённых Android-данных не восстановило DNS из базы"
    [[ "$(jq -r '.max_passwords' "$root/etc/wdtt/passwords.json")" == "77" ]] ||
        fail "принятие сохранённых Android-данных изменило лимит клиентов"
    [[ "$(jq -r '.default_ports' "$root/etc/wdtt/passwords.json")" == "56200,56201,9200" ]] ||
        fail "принятие сохранённых Android-данных изменило сохранённые порты"
    grep -Fqx 'Managed by WDTT Plus standalone server installer' \
        "$root/var/lib/wdtt-server-installer/ownership" ||
        fail "принятие сохранённых Android-данных не создало метку владения"
    [[ ! -e "$root/etc/wdtt/.android-deploy-preserved" ]] ||
        fail "после успешного принятия осталась Android-метка сохранённых данных"
    [[ -f "$root/var/lib/wdtt-server-installer/.test-service-active" ]] ||
        fail "восстановленная служба не запущена"
    [[ -f "$root/var/lib/wdtt-server-installer/.test-service-enabled" ]] ||
        fail "восстановленная служба не включена"
    [[ "$(sha256sum "$root/etc/wdtt/passwords.json" | awk '{print $1}')" == "$database_before" ]] ||
        fail "принятие сохранённых Android-данных изменило базу"
    [[ "$(sha256sum "$root/etc/wdtt/wg-keys.dat" | awk '{print $1}')" == "$keys_before" ]] ||
        fail "принятие сохранённых Android-данных изменило WireGuard-ключи"
    [[ "$(sha256sum "$root/etc/wdtt/operator-state" | awk '{print $1}')" == "$state_before" ]] ||
        fail "принятие сохранённых Android-данных изменило дополнительный файл"
    pass "сохранённые Android-данные принимаются только явно и без потерь"
}

test_failed_preserved_android_adoption_restores_data_only_state() {
    local sandbox root binary output database_before keys_before state_before
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/standalone-server"
    output="$sandbox/output"
    mkdir -p "$root"
    make_fake_binary "$binary" "standalone-failing"
    make_preserved_android_data "$root" "SafeOwnerPassword42"
    database_before="$(sha256sum "$root/etc/wdtt/passwords.json" | awk '{print $1}')"
    keys_before="$(sha256sum "$root/etc/wdtt/wg-keys.dat" | awk '{print $1}')"
    state_before="$(sha256sum "$root/etc/wdtt/operator-state" | awk '{print $1}')"

    expect_failure "$output" env \
        WDTT_INSTALLER_TEST_MODE=1 \
        WDTT_INSTALLER_TEST_ROOT="$root" \
        WDTT_INSTALLER_TEST_FAIL_AT=files_replaced \
        "$INSTALLER" adopt-android --binary "$binary" --yes

    [[ ! -e "$root/usr/local/bin/wdtt-server" ]] ||
        fail "откат принятия сохранённых данных оставил бинарник"
    [[ ! -e "$root/etc/systemd/system/wdtt.service" ]] ||
        fail "откат принятия сохранённых данных оставил unit"
    [[ ! -e "$root/var/lib/wdtt-server-installer/ownership" ]] ||
        fail "откат принятия сохранённых данных оставил standalone-владение"
    grep -Fxq 'Preserved by WDTT Plus Android deploy' \
        "$root/etc/wdtt/.android-deploy-preserved" ||
        fail "откат не восстановил точную Android-метку сохранённых данных"
    [[ "$(sha256sum "$root/etc/wdtt/passwords.json" | awk '{print $1}')" == "$database_before" ]] ||
        fail "откат принятия сохранённых данных изменил базу"
    [[ "$(sha256sum "$root/etc/wdtt/wg-keys.dat" | awk '{print $1}')" == "$keys_before" ]] ||
        fail "откат принятия сохранённых данных изменил WireGuard-ключи"
    [[ "$(sha256sum "$root/etc/wdtt/operator-state" | awk '{print $1}')" == "$state_before" ]] ||
        fail "откат принятия сохранённых данных изменил дополнительный файл"
    [[ ! -e "$root/var/lib/wdtt-server-installer/transaction" ]] ||
        fail "после отката принятия сохранённых данных остался журнал"
    run_installer "$root" check --binary "$binary" >/dev/null ||
        fail "после отката сохранённые Android-данные больше не распознаются"
    pass "ошибка принятия точно возвращает состояние без службы и бинарника"
}

test_preserved_android_data_rejects_forged_or_unsafe_marker() {
    local sandbox root binary output marker target
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/standalone-server"
    output="$sandbox/output"
    marker="$root/etc/wdtt/.android-deploy-preserved"
    target="$sandbox/marker-target"
    mkdir -p "$root"
    make_fake_binary "$binary" "standalone-safe"
    make_preserved_android_data "$root" "SafeOwnerPassword42"

    printf '%s\n' 'forged marker' >"$marker"
    chmod 0600 "$marker"
    expect_failure "$output" run_installer "$root" adopt-android --binary "$binary" --yes
    [[ ! -e "$root/usr/local/bin/wdtt-server" && ! -e "$root/etc/systemd/system/wdtt.service" ]] ||
        fail "поддельная метка позволила изменить сервер"

    printf '%s\n%s\n' \
        'Preserved by WDTT Plus Android deploy' \
        'unexpected extra content' >"$marker"
    chmod 0600 "$marker"
    expect_failure "$output" run_installer "$root" adopt-android --binary "$binary" --yes
    [[ ! -e "$root/usr/local/bin/wdtt-server" && ! -e "$root/etc/systemd/system/wdtt.service" ]] ||
        fail "метка с лишним содержимым позволила изменить сервер"

    printf '%s\n' 'Preserved by WDTT Plus Android deploy' >"$target"
    chmod 0600 "$target"
    rm -f "$marker"
    ln -s "$target" "$marker"
    expect_failure "$output" run_installer "$root" adopt-android --binary "$binary" --yes
    [[ ! -e "$root/usr/local/bin/wdtt-server" && ! -e "$root/etc/systemd/system/wdtt.service" ]] ||
        fail "symlink метки позволил изменить сервер"
    pass "поддельная и небезопасная метка сохранённых данных отклоняются"
}

test_interrupted_preserved_android_adoption_recovers_before_retry() {
    local sandbox root binary output database_before keys_before
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/standalone-server"
    output="$sandbox/output"
    mkdir -p "$root"
    make_fake_binary "$binary" "standalone-interrupted"
    make_preserved_android_data "$root" "SafeOwnerPassword42"
    database_before="$(sha256sum "$root/etc/wdtt/passwords.json" | awk '{print $1}')"
    keys_before="$(sha256sum "$root/etc/wdtt/wg-keys.dat" | awk '{print $1}')"

    expect_failure "$output" env \
        WDTT_INSTALLER_TEST_MODE=1 \
        WDTT_INSTALLER_TEST_ROOT="$root" \
        WDTT_INSTALLER_TEST_FAIL_AT=files_replaced \
        WDTT_INSTALLER_TEST_LEAVE_TRANSACTION=1 \
        "$INSTALLER" adopt-android --binary "$binary" --yes
    [[ -f "$root/var/lib/wdtt-server-installer/transaction" ]] ||
        fail "прерванное принятие сохранённых данных не оставило журнал"

    make_fake_binary "$binary" "standalone-retry"
    run_installer "$root" adopt-android --binary "$binary" --yes >/dev/null

    [[ "$("$root/usr/local/bin/wdtt-server" --build-id)" == "standalone-retry" ]] ||
        fail "повтор не установил бинарник после восстановления прерванного принятия"
    [[ ! -e "$root/var/lib/wdtt-server-installer/transaction" ]] ||
        fail "после повторного принятия остался журнал"
    [[ "$(sha256sum "$root/etc/wdtt/passwords.json" | awk '{print $1}')" == "$database_before" ]] ||
        fail "восстановление прерванного принятия изменило базу"
    [[ "$(sha256sum "$root/etc/wdtt/wg-keys.dat" | awk '{print $1}')" == "$keys_before" ]] ||
        fail "восстановление прерванного принятия изменило WireGuard-ключи"
    pass "прерванное принятие сохранённых Android-данных восстанавливается и повторяется"
}

test_android_backup_history_survives_adoption() {
    local sandbox root old_binary new_binary snapshot before
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    old_binary="$sandbox/android-server"
    new_binary="$sandbox/standalone-server"
    snapshot="$root/var/lib/wdtt-server-installer/backups/user/snapshots/20260902T120000Z-abcdef123456.wdtt-snapshot"
    mkdir -p "$root"
    make_fake_binary "$old_binary" "android-old"
    make_fake_binary "$new_binary" "standalone-new"
    make_android_deploy_install "$root" "$old_binary" "SafeOwnerPassword42"
    mkdir -p "$(dirname "$snapshot")"
    chmod 0700 \
        "$root/var/lib/wdtt-server-installer" \
        "$root/var/lib/wdtt-server-installer/backups" \
        "$root/var/lib/wdtt-server-installer/backups/user" \
        "$(dirname "$snapshot")"
    printf '%s\n' '{"format":"wdtt-server-snapshot"}' >"$snapshot"
    chmod 0600 "$snapshot"
    before="$(sha256sum "$snapshot" | awk '{print $1}')"

    run_installer "$root" adopt-android --binary "$new_binary" --yes >/dev/null

    [[ -f "$snapshot" ]] || fail "история автоматических копий удалена при принятии Android-деплоя"
    [[ "$(sha256sum "$snapshot" | awk '{print $1}')" == "$before" ]] ||
        fail "история автоматических копий изменена при принятии Android-деплоя"
    pass "автоматические копии Android-деплоя сохраняются при принятии установщиком"
}

test_android_adoption_requires_current_contract_marker() {
    local sandbox root old_binary new_binary output
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    old_binary="$sandbox/android-server"
    new_binary="$sandbox/standalone-server"
    output="$sandbox/output"
    mkdir -p "$root"
    make_fake_binary "$old_binary" "android-old"
    make_fake_binary "$new_binary" "standalone-new"
    make_android_deploy_install "$root" "$old_binary" "SafeOwnerPassword42"
    sed -i '/^# WDTT deploy compatibility:/d' "$root/etc/systemd/system/wdtt.service"

    expect_failure "$output" run_installer "$root" adopt-android --binary "$new_binary" --yes
    grep -Fq "совместимую Android-установку" "$output" ||
        fail "устаревший Android unit был принят без версии контракта"
    [[ "$("$root/usr/local/bin/wdtt-server" --build-id)" == "android-old" ]] ||
        fail "отказ принятия изменил Android-бинарник"
    [[ ! -e "$root/var/lib/wdtt-server-installer/ownership" ]] ||
        fail "отказ принятия создал standalone-метку"
    pass "Android-установка без версии контракта не принимается"
}

test_failed_android_adoption_restores_legacy_owner() {
    local sandbox root old_binary new_binary output before
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    old_binary="$sandbox/android-server"
    new_binary="$sandbox/standalone-server"
    output="$sandbox/output"
    mkdir -p "$root"
    make_fake_binary "$old_binary" "android-old"
    make_fake_binary "$new_binary" "standalone-new"
    make_android_deploy_install "$root" "$old_binary" "SafeOwnerPassword42"
    before="$(sha256sum "$root/etc/wdtt/passwords.json" | awk '{print $1}')"

    expect_failure "$output" env \
        WDTT_INSTALLER_TEST_MODE=1 \
        WDTT_INSTALLER_TEST_ROOT="$root" \
        WDTT_INSTALLER_TEST_FAIL_AT=files_replaced \
        "$INSTALLER" adopt-android --binary "$new_binary" --yes
    grep -Fq "Managed by WDTT Plus Android deploy" "$root/etc/systemd/system/wdtt.service" ||
        fail "откат не вернул Android unit"
    [[ "$("$root/usr/local/bin/wdtt-server" --build-id)" == "android-old" ]] ||
        fail "откат не вернул исходный Android-бинарник"
    [[ "$(sha256sum "$root/etc/wdtt/passwords.json" | awk '{print $1}')" == "$before" ]] ||
        fail "откат принятия изменил базу"
    [[ ! -e "$root/var/lib/wdtt-server-installer/ownership" ]] ||
        fail "откат принятия оставил standalone-метку"
    [[ "$(stat -c '%a' "$root/etc/wdtt")" == "755" ]] ||
        fail "откат принятия не вернул исходные права каталога"
    [[ "$(stat -c '%a' "$root/etc/wdtt/server.log")" == "644" ]] ||
        fail "откат принятия не вернул исходные права файла"
    run_installer "$root" check --binary "$new_binary" >/dev/null ||
        fail "после отката Android-установка больше не распознаётся"
    pass "неуспешное принятие возвращает Android-установку"
}

test_handoff_android_preserves_data_and_allows_roundtrip() {
    local sandbox root binary config snapshot database_before keys_before snapshot_before
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/wdtt-server"
    config="$sandbox/initial.json"
    snapshot="$root/var/lib/wdtt-server-installer/backups/user/snapshots/manual-test.wdtt-snapshot"
    mkdir -p "$root"
    make_fake_binary "$binary" "standalone-source"
    make_config "$config" "SafeOwnerPassword42"
    run_installer "$root" install --binary "$binary" --config "$config" --yes >/dev/null

    mkdir -p "$(dirname "$snapshot")"
    chmod 0700 \
        "$root/var/lib/wdtt-server-installer/backups" \
        "$root/var/lib/wdtt-server-installer/backups/user" \
        "$(dirname "$snapshot")"
    printf '%s\n' '{"format":"wdtt-server-snapshot","source":"handoff-test"}' >"$snapshot"
    chmod 0600 "$snapshot"
    database_before="$(sha256sum "$root/etc/wdtt/passwords.json" | awk '{print $1}')"
    keys_before="$(sha256sum "$root/etc/wdtt/wg-keys.dat" | awk '{print $1}')"
    snapshot_before="$(sha256sum "$snapshot" | awk '{print $1}')"

    run_installer "$root" handoff-android --yes >/dev/null

    grep -Fqx '# WDTT runtime interface: wdtt0' "$root/etc/systemd/system/wdtt.service" ||
        fail "передача не оставила сведения об интерфейсе для старых Android-приложений"

    android_probe=$(python3 - "$REPOSITORY_ROOT/app/src/main/java/com/wdtt/plus/ui/DeployTab.kt" <<'PY'
import pathlib,sys
source=pathlib.Path(sys.argv[1]).read_text()
function=source.split('internal fun standaloneInstallerOwnershipProbeScript',1)[1].split('internal fun deploymentOwnershipFromProbe',1)[0]
body=function.split('"""',1)[1].split('""".trimIndent()',1)[0]
helpers=pathlib.Path(sys.argv[1]).with_name('ServerInstallationProbe.kt').read_text().split('"""',2)[1]
print((helpers+'\n'+body).replace("${'$'}",'$').replace('${shellQuote(normalizedPrefix)}','"$1"'))
PY
    )
    android_result=$(bash -c "$android_probe" bash "$root")
    grep -Fxq 'WDTT_ANDROID_DEPLOY_MANAGED=1' <<< "$android_result" ||
        fail "настоящая проверка Android не распознала результат handoff-android"

    grep -Fqx '# Managed by WDTT Plus Android deploy' \
        "$root/etc/systemd/system/wdtt.service" ||
        fail "передача не записала Android ownership-маркер"
    grep -Fqx '# WDTT deploy compatibility: 1' \
        "$root/etc/systemd/system/wdtt.service" ||
        fail "передача не записала версию Android-контракта"
    ! grep -Fq 'standalone server installer' "$root/etc/systemd/system/wdtt.service" ||
        fail "после передачи в unit осталась standalone-метка"
    [[ ! -e "$root/var/lib/wdtt-server-installer/ownership" ]] ||
        fail "после передачи осталась standalone-метка владения"
    [[ ! -e "$root/var/lib/wdtt-server-installer/network-runtime.sh" ]] ||
        fail "после передачи остался standalone network helper"
    [[ -f "$root/var/lib/wdtt-server-installer/.standalone-state" ]] ||
        fail "после передачи потеряна безопасная метка каталога резервных копий"
    [[ "$(sha256sum "$root/etc/wdtt/passwords.json" | awk '{print $1}')" == "$database_before" ]] ||
        fail "передача изменила базу"
    [[ "$(sha256sum "$root/etc/wdtt/wg-keys.dat" | awk '{print $1}')" == "$keys_before" ]] ||
        fail "передача изменила WireGuard-ключи"
    [[ "$(sha256sum "$snapshot" | awk '{print $1}')" == "$snapshot_before" ]] ||
        fail "передача изменила пользовательскую резервную копию"
    [[ "$("$root/usr/local/bin/wdtt-server" --build-id)" == "standalone-source" ]] ||
        fail "передача заменила серверный бинарник"

    run_installer "$root" check --binary "$binary" >/dev/null ||
        fail "результат передачи не распознаётся как совместимый Android-деплой"
    run_installer "$root" adopt-android --binary "$binary" --yes >/dev/null
    grep -Fqx 'Managed by WDTT Plus standalone server installer' \
        "$root/var/lib/wdtt-server-installer/ownership" ||
        fail "обратное принятие Android-деплоя не восстановило standalone-владение"
    [[ "$(sha256sum "$snapshot" | awk '{print $1}')" == "$snapshot_before" ]] ||
        fail "обратное принятие изменило пользовательскую резервную копию"
    pass "ручная установка передаётся Android-деплою без потери данных и принимается обратно"
}

test_handoff_android_rejects_non_owned_install() {
    local sandbox root binary output
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/android-server"
    output="$sandbox/handoff.out"
    mkdir -p "$root"
    make_fake_binary "$binary" "android-owned"
    make_android_deploy_install "$root" "$binary" "SafeOwnerPassword42"

    expect_failure "$output" run_installer "$root" handoff-android --yes
    grep -Fq "требует собственную ручную установку" "$output" ||
        fail "handoff-android не объяснил отказ для Android-владения"
    [[ "$("$root/usr/local/bin/wdtt-server" --build-id)" == "android-owned" ]] ||
        fail "отказ handoff-android изменил Android-бинарник"
    [[ ! -e "$root/var/lib/wdtt-server-installer/ownership" ]] ||
        fail "отказ handoff-android создал standalone-владение"
    pass "передача Android-деплою доступна только для собственной ручной установки"
}

test_failed_handoff_android_rolls_back_owner_and_data() {
    local sandbox root binary config output unit_before database_before keys_before
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/wdtt-server"
    config="$sandbox/initial.json"
    output="$sandbox/handoff.out"
    mkdir -p "$root"
    make_fake_binary "$binary" "standalone-source"
    make_config "$config" "SafeOwnerPassword42"
    run_installer "$root" install --binary "$binary" --config "$config" --yes >/dev/null
    unit_before="$(sha256sum "$root/etc/systemd/system/wdtt.service" | awk '{print $1}')"
    database_before="$(sha256sum "$root/etc/wdtt/passwords.json" | awk '{print $1}')"
    keys_before="$(sha256sum "$root/etc/wdtt/wg-keys.dat" | awk '{print $1}')"

    expect_failure "$output" env \
        WDTT_INSTALLER_TEST_MODE=1 \
        WDTT_INSTALLER_TEST_ROOT="$root" \
        WDTT_INSTALLER_TEST_FAIL_AT=files_replaced \
        "$INSTALLER" handoff-android --yes

    [[ "$(sha256sum "$root/etc/systemd/system/wdtt.service" | awk '{print $1}')" == "$unit_before" ]] ||
        fail "откат передачи не вернул standalone unit"
    grep -Fqx 'Managed by WDTT Plus standalone server installer' \
        "$root/var/lib/wdtt-server-installer/ownership" ||
        fail "откат передачи не вернул standalone-владение"
    [[ -x "$root/var/lib/wdtt-server-installer/network-runtime.sh" ]] ||
        fail "откат передачи не вернул network helper"
    [[ "$(sha256sum "$root/etc/wdtt/passwords.json" | awk '{print $1}')" == "$database_before" ]] ||
        fail "откат передачи изменил базу"
    [[ "$(sha256sum "$root/etc/wdtt/wg-keys.dat" | awk '{print $1}')" == "$keys_before" ]] ||
        fail "откат передачи изменил WireGuard-ключи"
    [[ ! -e "$root/var/lib/wdtt-server-installer/transaction" ]] ||
        fail "после отката передачи остался журнал"
    run_installer "$root" check --binary "$binary" >/dev/null ||
        fail "после отката ручная установка не проходит проверку"
    pass "ошибка передачи полностью возвращает ручного владельца и данные"
}

test_handoff_android_preserves_owned_firewall_rule() {
    local sandbox root binary config rule
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/wdtt-server"
    config="$sandbox/initial.json"
    rule="$root/var/lib/wdtt-server-installer/.test-firewall-56000"
    mkdir -p "$root"
    make_fake_binary "$binary" "standalone-source"
    make_config "$config" "SafeOwnerPassword42"
    WDTT_INSTALLER_TEST_MODE=1 \
        WDTT_INSTALLER_TEST_ROOT="$root" \
        WDTT_INSTALLER_TEST_FIREWALL=ufw \
        "$INSTALLER" install --binary "$binary" --config "$config" \
        --firewall open --yes >/dev/null
    [[ -f "$rule" ]] || fail "подготовка не создала собственное firewall-правило"

    WDTT_INSTALLER_TEST_MODE=1 \
        WDTT_INSTALLER_TEST_ROOT="$root" \
        WDTT_INSTALLER_TEST_FIREWALL=ufw \
        "$INSTALLER" handoff-android --yes >/dev/null

    [[ -f "$rule" ]] || fail "передача удалила рабочее firewall-правило DTLS-порта"
    grep -Fxq 'manager=ufw' "$root/var/lib/wdtt-server-installer/firewall-state" ||
        fail "передача потеряла безопасную метку firewall-правила"
    run_installer "$root" check --binary "$binary" >/dev/null ||
        fail "сохранённая firewall-метка мешает распознать Android-деплой"
    pass "передача сохраняет рабочее firewall-правило и его безопасную метку"
}

test_failed_handoff_preserves_owned_firewall_rule() {
    local sandbox root binary config output rule firewall_state
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/wdtt-server"
    config="$sandbox/initial.json"
    output="$sandbox/handoff.out"
    rule="$root/var/lib/wdtt-server-installer/.test-firewall-56000"
    firewall_state="$root/var/lib/wdtt-server-installer/firewall-state"
    mkdir -p "$root"
    make_fake_binary "$binary" "standalone-source"
    make_config "$config" "SafeOwnerPassword42"
    WDTT_INSTALLER_TEST_MODE=1 \
        WDTT_INSTALLER_TEST_ROOT="$root" \
        WDTT_INSTALLER_TEST_FIREWALL=ufw \
        "$INSTALLER" install --binary "$binary" --config "$config" \
        --firewall open --yes >/dev/null

    expect_failure "$output" env \
        WDTT_INSTALLER_TEST_MODE=1 \
        WDTT_INSTALLER_TEST_ROOT="$root" \
        WDTT_INSTALLER_TEST_FIREWALL=ufw \
        WDTT_INSTALLER_TEST_FAIL_AT=firewall_applied \
        "$INSTALLER" handoff-android --yes

    [[ -f "$rule" ]] || fail "ошибка передачи удалила собственное firewall-правило"
    grep -Fxq 'manager=ufw' "$firewall_state" ||
        fail "откат передачи не вернул состояние владельца firewall"
    grep -Fxq 'port=56000' "$firewall_state" ||
        fail "откат передачи вернул firewall-состояние с неверным портом"
    grep -Fqx 'Managed by WDTT Plus standalone server installer' \
        "$root/var/lib/wdtt-server-installer/ownership" ||
        fail "откат firewall-этапа не вернул standalone-владение"
    pass "ошибка передачи сохраняет firewall-правило, метку и владельца"
}

test_handoff_preserves_disabled_and_stopped_service() {
    local sandbox root binary config
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/wdtt-server"
    config="$sandbox/initial.json"
    mkdir -p "$root"
    make_fake_binary "$binary" "standalone-source"
    make_config "$config" "SafeOwnerPassword42"
    run_installer "$root" install --binary "$binary" --config "$config" --yes >/dev/null
    rm -f \
        "$root/var/lib/wdtt-server-installer/.test-service-active" \
        "$root/var/lib/wdtt-server-installer/.test-service-enabled"

    run_installer "$root" handoff-android --yes >/dev/null

    [[ ! -e "$root/var/lib/wdtt-server-installer/.test-service-active" ]] ||
        fail "передача самовольно оставила остановленную службу активной"
    [[ ! -e "$root/var/lib/wdtt-server-installer/.test-service-enabled" ]] ||
        fail "передача самовольно включила отключённую службу"
    grep -Fqx '# Managed by WDTT Plus Android deploy' \
        "$root/etc/systemd/system/wdtt.service" ||
        fail "остановленная служба не была передана Android-деплою"
    pass "передача проверяет, но сохраняет отключённое и остановленное состояние службы"
}

test_interrupted_committed_handoff_finishes_safely() {
    local sandbox root binary config output database_before
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/wdtt-server"
    config="$sandbox/initial.json"
    output="$sandbox/handoff.out"
    mkdir -p "$root"
    make_fake_binary "$binary" "standalone-source"
    make_config "$config" "SafeOwnerPassword42"
    run_installer "$root" install --binary "$binary" --config "$config" --yes >/dev/null
    database_before="$(sha256sum "$root/etc/wdtt/passwords.json" | awk '{print $1}')"

    expect_failure "$output" env \
        WDTT_INSTALLER_TEST_MODE=1 \
        WDTT_INSTALLER_TEST_ROOT="$root" \
        WDTT_INSTALLER_TEST_FAIL_AT=committed \
        WDTT_INSTALLER_TEST_LEAVE_TRANSACTION=1 \
        "$INSTALLER" handoff-android --yes
    [[ -f "$root/var/lib/wdtt-server-installer/transaction" ]] ||
        fail "тестовый обрыв не оставил журнал завершённой передачи"

    run_installer "$root" handoff-android --yes >"$output"
    grep -Fq "Передача Android-деплою уже была проверена и завершена" "$output" ||
        fail "повтор не распознал проверенную передачу"
    grep -Fqx '# Managed by WDTT Plus Android deploy' \
        "$root/etc/systemd/system/wdtt.service" ||
        fail "восстановление завершённой передачи не сохранило Android-владение"
    [[ ! -e "$root/var/lib/wdtt-server-installer/transaction" ]] ||
        fail "после завершения передачи остался журнал"
    [[ ! -e "$root/var/lib/wdtt-server-installer/ownership" ]] ||
        fail "после завершения передачи осталась standalone-метка"
    [[ "$(sha256sum "$root/etc/wdtt/passwords.json" | awk '{print $1}')" == "$database_before" ]] ||
        fail "завершение прерванной передачи изменило базу"
    pass "проверенная прерванная передача безопасно завершается повторным запуском"
}

test_regular_install_finishes_committed_handoff_recovery() {
    local sandbox root binary config output
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/wdtt-server"
    config="$sandbox/initial.json"
    output="$sandbox/recovery.out"
    mkdir -p "$root"
    make_fake_binary "$binary" "standalone-source"
    make_config "$config" "SafeOwnerPassword42"
    run_installer "$root" install --binary "$binary" --config "$config" --yes >/dev/null

    expect_failure "$output" env \
        WDTT_INSTALLER_TEST_MODE=1 \
        WDTT_INSTALLER_TEST_ROOT="$root" \
        WDTT_INSTALLER_TEST_FAIL_AT=committed \
        WDTT_INSTALLER_TEST_LEAVE_TRANSACTION=1 \
        "$INSTALLER" handoff-android --yes

    run_installer "$root" install --binary "$binary" --yes >"$output"
    grep -Fq "Передача Android-деплою уже была проверена и завершена" "$output" ||
        fail "обычный install не завершил проверенную передачу"
    [[ ! -e "$root/var/lib/wdtt-server-installer/transaction" ]] ||
        fail "обычный install оставил журнал завершённой передачи"
    grep -Fqx '# Managed by WDTT Plus Android deploy' \
        "$root/etc/systemd/system/wdtt.service" ||
        fail "обычный install неверно вернул standalone-владение после commit"
    pass "обычный install завершает прерванную после commit передачу без повторной установки"
}

test_failed_health_check_rolls_back_first_install() {
    local sandbox root binary config output
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/wdtt-server"
    config="$sandbox/initial.json"
    output="$sandbox/output"
    mkdir -p "$root"
    make_fake_binary "$binary" "11"
    make_config "$config" "SafeOwnerPassword42"

    expect_failure "$output" env \
        WDTT_INSTALLER_TEST_MODE=1 \
        WDTT_INSTALLER_TEST_ROOT="$root" \
        WDTT_INSTALLER_TEST_FAIL_HEALTH=1 \
        "$INSTALLER" install --binary "$binary" --config "$config" --yes

    [[ ! -e "$root/usr/local/bin/wdtt-server" ]] || fail "откат оставил бинарник"
    [[ ! -e "$root/etc/systemd/system/wdtt.service" ]] || fail "откат оставил unit"
    [[ ! -e "$root/etc/wdtt/passwords.json" ]] || fail "откат оставил созданную базу"

    run_installer "$root" install --binary "$binary" --config "$config" --dry-run >/dev/null ||
        fail "после отката установка ошибочно считается чужой"
    pass "неуспешная первая установка откатывается"
}

test_rejects_malformed_config() {
    local sandbox root binary config output
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/wdtt-server"
    config="$sandbox/initial.json"
    output="$sandbox/output"
    mkdir -p "$root"
    make_fake_binary "$binary" "11"
    printf '%s\n' '{"main_password":' >"$config"
    chmod 0600 "$config"

    expect_failure "$output" run_installer "$root" check --binary "$binary" --config "$config"
    grep -Fq "не прошла проверку структуры" "$output" ||
        fail "нет понятной ошибки структуры JSON"
    pass "повреждённая конфигурация отклоняется"
}

test_failed_update_restores_previous_binary() {
    local sandbox root binary config output before
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/wdtt-server"
    config="$sandbox/initial.json"
    output="$sandbox/output"
    mkdir -p "$root"
    make_fake_binary "$binary" "11"
    make_config "$config" "SafeOwnerPassword42"
    run_installer "$root" install --binary "$binary" --config "$config" --yes >/dev/null
    before="$(sha256sum "$root/etc/wdtt/passwords.json" | awk '{print $1}')"

    make_fake_binary "$binary" "12"
    expect_failure "$output" env \
        WDTT_INSTALLER_TEST_MODE=1 \
        WDTT_INSTALLER_TEST_ROOT="$root" \
        WDTT_INSTALLER_TEST_FAIL_HEALTH=1 \
        "$INSTALLER" install --binary "$binary" --yes

    [[ "$("$root/usr/local/bin/wdtt-server" --build-id)" == "11" ]] ||
        fail "откат обновления не вернул прежний бинарник"
    [[ "$(sha256sum "$root/etc/wdtt/passwords.json" | awk '{print $1}')" == "$before" ]] ||
        fail "неуспешное обновление изменило базу"
    local status_output
    status_output="$(run_installer "$root" status)"
    grep -Fq "Состояние установки: ручная установка TARVIS" <<<"$status_output" ||
        fail "после отката потеряна метка владения: $status_output"
    pass "неуспешное обновление возвращает прежнюю версию"
}

test_real_server_binary_passes_preflight() {
    local sandbox root binary config
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/wdtt-server"
    config="$sandbox/initial.json"
    mkdir -p "$root"
    (
        cd "$REPOSITORY_ROOT"
        GOOS=linux GOARCH=amd64 CGO_ENABLED=0 \
            go build -trimpath -o "$binary" .
    )
    make_config "$config" "SafeOwnerPassword42"

    run_installer "$root" install --binary "$binary" --config "$config" --dry-run >/dev/null
    pass "реальный wdtt-server проходит preflight"
}

test_rejects_symlinked_test_root() {
    local sandbox target linked output
    new_sandbox
    sandbox="$NEW_SANDBOX"
    target="$sandbox/target"
    linked="$sandbox/linked"
    output="$sandbox/output"
    mkdir -p "$target"
    ln -s "$target" "$linked"

    expect_failure "$output" env \
        WDTT_INSTALLER_TEST_MODE=1 \
        WDTT_INSTALLER_TEST_ROOT="$linked" \
        "$INSTALLER" status
    grep -Fq "обычным каталогом" "$output" ||
        fail "символическая ссылка тестового корня не отклонена"
    pass "тестовый корень через symlink запрещён"
}

test_init_config_creates_protected_file() {
    local sandbox root password_file output_config output secret
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    password_file="$sandbox/password"
    output_config="$sandbox/generated.json"
    output="$sandbox/output"
    secret="AnotherSafeOwner42"
    mkdir -p "$root"
    printf '%s\n' "$secret" >"$password_file"
    chmod 0600 "$password_file"

    run_installer "$root" init-config \
        --output "$output_config" \
        --password-file "$password_file" \
        --yes >"$output"

    [[ -f "$output_config" && "$(stat -c '%a' "$output_config")" == "600" ]] ||
        fail "init-config не создал закрытый файл"
    [[ "$(jq -r '.main_password' "$output_config")" == "$secret" ]] ||
        fail "init-config записал неверный пароль"
    grep -Fq "$secret" "$output" &&
        fail "init-config раскрыл пароль в выводе"
    pass "init-config безопасно создаёт закрытую конфигурацию"
}

test_bot_settings_install_update_preserve_and_rollback() {
    local sandbox root binary config bot empty_bot output before count
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/wdtt-server"
    config="$sandbox/initial.json"
    bot="$sandbox/bot.json"
    empty_bot="$sandbox/empty-bot.json"
    output="$sandbox/output"
    mkdir -p "$root"
    make_fake_binary "$binary" "bot-settings-fixture"
    make_config "$config" "SafeOwnerPassword42"
    printf '%s\n' '{"admin_id":"123456789","bot_token":"123456789:first_fixture_token"}' >"$bot"
    printf '%s\n' '{"admin_id":"","bot_token":""}' >"$empty_bot"
    chmod 0600 "$bot" "$empty_bot"

    run_installer "$root" install --binary "$binary" --config "$config" --bot-config "$bot" --yes >"$output"
    jq -e '.admin_id == "123456789" and .bot_token == "123456789:first_fixture_token"' "$root/etc/wdtt/passwords.json" >/dev/null ||
        fail "первая установка не записала бота"
    if grep -Fq 'first_fixture_token' "$output" "$root/etc/systemd/system/wdtt.service"; then
        fail "токен бота раскрыт в выводе или unit"
    fi
    # Keep a server extension and a separate WireGuard-key file across the bot-only update.
    jq '.future_extension = {keep: true}' "$root/etc/wdtt/passwords.json" >"$sandbox/db.new"
    install -m 0600 "$sandbox/db.new" "$root/etc/wdtt/passwords.json"
    printf 'fixture-keys-do-not-change\n' >"$root/etc/wdtt/operator-state"
    chmod 0600 "$root/etc/wdtt/operator-state"
    before="$(sha256sum "$root/etc/wdtt/passwords.json" | awk '{print $1}')"
    run_installer "$root" install --binary "$binary" --bot-config "$empty_bot" --yes >/dev/null
    [[ "$(sha256sum "$root/etc/wdtt/passwords.json" | awk '{print $1}')" == "$before" ]] ||
        fail "пустые настройки затёрли текущего бота"
    pass "бот при первой установке настраивается, пустой ввод сохраняет серверные значения"

    printf '%s\n' '{"admin_id":"987654321","bot_token":"987654321:second_fixture_token"}' >"$bot"
    run_installer "$root" install --binary "$binary" --bot-config "$bot" --yes >"$output"
    jq -e '.admin_id == "987654321" and .bot_token == "987654321:second_fixture_token" and .future_extension.keep == true' "$root/etc/wdtt/passwords.json" >/dev/null ||
        fail "обновление бота потеряло настройки"
    grep -Fxq 'fixture-keys-do-not-change' "$root/etc/wdtt/operator-state" || fail "изменён посторонний файл"
    count="$(find "$root/var/lib/wdtt-server-installer/backups" -mindepth 1 -maxdepth 1 -type d | wc -l)"
    run_installer "$root" install --binary "$binary" --bot-config "$bot" --yes >"$output"
    [[ "$(find "$root/var/lib/wdtt-server-installer/backups" -mindepth 1 -maxdepth 1 -type d | wc -l)" == "$count" ]] || fail "повтор одинаковых настроек создал лишнюю копию"
    pass "обновление одного бота сохраняет базу, повтор не перезапускает актуальную установку"

    before="$(sha256sum "$root/etc/wdtt/passwords.json" | awk '{print $1}')"
    run_installer "$root" check --binary "$binary" --disable-bot >"$output"
    grep -Fq 'отключить; ID администратора и токен будут удалены' "$output" || fail "отключение бота не показано в плане"
    [[ "$(sha256sum "$root/etc/wdtt/passwords.json" | awk '{print $1}')" == "$before" ]] || fail "проверка плана отключила бота"
    expect_failure "$output" run_installer "$root" install --binary "$binary" --bot-config "$bot" --disable-bot --yes
    [[ "$(sha256sum "$root/etc/wdtt/passwords.json" | awk '{print $1}')" == "$before" ]] || fail "конфликт выбора изменил бота"
    expect_failure "$output" env WDTT_INSTALLER_TEST_MODE=1 WDTT_INSTALLER_TEST_ROOT="$root" \
        WDTT_INSTALLER_TEST_FAIL_AT=database_replaced \
        "$INSTALLER" install --binary "$binary" --disable-bot --yes
    [[ "$(sha256sum "$root/etc/wdtt/passwords.json" | awk '{print $1}')" == "$before" ]] || fail "сбой отключения не восстановил бота"
    pass "отключение явно показано в плане; конфликт и сбой сохраняют прежнего бота"

    jq 'del(.admin_id,.bot_token)' "$root/etc/wdtt/passwords.json" >"$sandbox/before-without-bot.json"
    run_installer "$root" install --binary "$binary" --disable-bot --yes >"$output"
    jq -e '.admin_id == "" and .bot_token == ""' "$root/etc/wdtt/passwords.json" >/dev/null || fail "явное отключение не очистило бота"
    jq 'del(.admin_id,.bot_token)' "$root/etc/wdtt/passwords.json" >"$sandbox/after-without-bot.json"
    cmp -s "$sandbox/before-without-bot.json" "$sandbox/after-without-bot.json" || fail "отключение изменило остальную базу"
    grep -Fxq 'fixture-keys-do-not-change' "$root/etc/wdtt/operator-state" || fail "отключение затронуло посторонний файл"
    count="$(find "$root/var/lib/wdtt-server-installer/backups" -mindepth 1 -maxdepth 1 -type d | wc -l)"
    run_installer "$root" install --binary "$binary" --disable-bot --yes >/dev/null
    [[ "$(find "$root/var/lib/wdtt-server-installer/backups" -mindepth 1 -maxdepth 1 -type d | wc -l)" == "$count" ]] || fail "повтор отключения перезапустил службу"
    run_installer "$root" install --binary "$binary" --bot-config "$bot" --yes >/dev/null
    jq -e '.bot_token == "987654321:second_fixture_token"' "$root/etc/wdtt/passwords.json" >/dev/null || fail "повторная настройка не включила бота"
    pass "явное отключение очищает только бота; повтор идемпотентен, повторная настройка включает бота"

    before="$(sha256sum "$root/etc/wdtt/passwords.json" | awk '{print $1}')"
    printf '%s\n' '{"admin_id":"111111111","bot_token":"111111111:rollback_fixture_token"}' >"$bot"
    expect_failure "$output" env WDTT_INSTALLER_TEST_MODE=1 WDTT_INSTALLER_TEST_ROOT="$root" \
        WDTT_INSTALLER_TEST_FAIL_AT=database_replaced \
        "$INSTALLER" install --binary "$binary" --bot-config "$bot" --yes
    [[ "$(sha256sum "$root/etc/wdtt/passwords.json" | awk '{print $1}')" == "$before" ]] || fail "откат не восстановил прежнего бота"
    if grep -Fq 'rollback_fixture_token' "$output"; then fail "откат раскрыл токен"; fi
    pass "сбой после записи новых настроек бота откатывает прежнюю базу"
}

test_init_config_with_bot_and_bot_config_validation() {
    local sandbox root password_file output_config bot output binary
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    password_file="$sandbox/password"
    output_config="$sandbox/generated.json"
    bot="$sandbox/bot.json"
    binary="$sandbox/wdtt-server"
    output="$sandbox/output"
    mkdir -p "$root"
    printf '%s\n' 'SafeOwnerPassword42' >"$password_file"
    printf '%s\n' '{"admin_id":"123456789","bot_token":"123456789:init_fixture_token"}' >"$bot"
    chmod 0600 "$password_file" "$bot"
    run_installer "$root" init-config --output "$output_config" --password-file "$password_file" --bot-config "$bot" --yes >"$output"
    make_fake_binary "$binary" "bot-initial-json"
    run_installer "$root" install --binary "$binary" --config "$output_config" --yes >>"$output"
    jq -e '.bot_token == "123456789:init_fixture_token"' "$root/etc/wdtt/passwords.json" >/dev/null || fail "бот из начального JSON не принят"
    if grep -Fq 'init_fixture_token' "$output"; then fail "init-config раскрыл токен"; fi
    chmod 0644 "$bot"
    expect_failure "$output" run_installer "$root" check --binary "$binary" --bot-config "$bot"
    chmod 0600 "$bot"
    printf '%s\n' '{"admin_id":"123456789","bot_token":""}' >"$bot"
    expect_failure "$output" run_installer "$root" check --binary "$binary" --bot-config "$bot"
    pass "init-config принимает бота, открытый или неполный файл настроек отклоняется"
}

test_init_config_never_overwrites() {
    local sandbox root password_file output_config output before
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    password_file="$sandbox/password"
    output_config="$sandbox/generated.json"
    output="$sandbox/output"
    mkdir -p "$root"
    printf '%s\n' "AnotherSafeOwner42" >"$password_file"
    chmod 0600 "$password_file"
    printf '%s\n' "keep-me" >"$output_config"
    chmod 0600 "$output_config"
    before="$(sha256sum "$output_config" | awk '{print $1}')"

    expect_failure "$output" run_installer "$root" init-config \
        --output "$output_config" \
        --password-file "$password_file" \
        --yes
    [[ "$(sha256sum "$output_config" | awk '{print $1}')" == "$before" ]] ||
        fail "init-config перезаписал существующий файл"
    pass "init-config не перезаписывает существующий файл"
}

test_interactive_initial_bot_prompt_hides_token() {
    local sandbox root password_file output_config
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    password_file="$sandbox/password"
    output_config="$sandbox/interactive.json"
    mkdir -p "$root"
    printf '%s\n' 'SafeOwnerPassword42' >"$password_file"
    chmod 0600 "$password_file"
    python3 - "$INSTALLER" "$root" "$password_file" "$output_config" <<'PY'
import errno, json, os, pty, select, subprocess, sys, termios, time
installer,root,password_file,output=sys.argv[1:]
master,slave=pty.openpty()
env=dict(os.environ, WDTT_INSTALLER_TEST_MODE='1', WDTT_INSTALLER_TEST_ROOT=root)
process=subprocess.Popen([installer,'init-config','--output',output,'--password-file',password_file,
    '--dtls-port','56000','--wg-port','56001','--client-port','9000','--dns','1.1.1.1','--max-passwords','50'],
    stdin=slave,stdout=slave,stderr=slave,env=env)
transcript=bytearray()
token='123456789:interactive_fixture_token'
def wait_for(text):
    wanted=text.encode()
    deadline=time.monotonic()+10
    while wanted not in transcript:
        if time.monotonic()>deadline: raise AssertionError('Expected installer prompt missing')
        if select.select([master],[],[],0.1)[0]:
            try: chunk=os.read(master,65536)
            except OSError as e:
                if e.errno==errno.EIO: break
                raise
            if not chunk: break
            transcript.extend(chunk)
    if wanted not in transcript: raise AssertionError('Installer ended before expected prompt')
try:
    wait_for('Настроить Telegram-бота для управления')
    os.write(master,b'yes\n')
    wait_for('Telegram ID администратора: ')
    os.write(master,b'123456789\n')
    wait_for('Токен бота (ввод скрыт): ')
    deadline=time.monotonic()+2
    while termios.tcgetattr(slave)[3] & termios.ECHO:
        if time.monotonic()>deadline: raise AssertionError('Token input still has terminal echo enabled')
        time.sleep(0.01)
    os.write(master,(token+'\n').encode())
    wait_for('Закрытая начальная конфигурация создана')
    if process.wait(timeout=10)!=0: raise AssertionError('Interactive init-config failed')
    with open(output) as file: data=json.load(file)
    if data['bot_token']!=token or data['admin_id']!='123456789': raise AssertionError('Bot settings missing from initial config')
    if token.encode() in transcript: raise AssertionError('Token was echoed to terminal')
finally:
    if process.poll() is None: process.kill(); process.wait()
    os.close(master); os.close(slave)
PY
    pass "интерактивная установка предлагает бота и не показывает вводимый токен"
}

test_monitor_reports_safe_aggregates() {
    local sandbox root binary config database pending output
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/wdtt-server"
    config="$sandbox/initial.json"
    output="$sandbox/monitor.out"
    mkdir -p "$root"
    make_fake_binary "$binary" "11"
    make_config "$config" "SafeOwnerPassword42"
    run_installer "$root" install --binary "$binary" --config "$config" --yes >/dev/null

    database="$root/etc/wdtt/passwords.json"
    pending="$sandbox/passwords.json"
    jq '
        .passwords.alpha = {
            label: "secret label",
            vk_hash: "SECRET_HASH",
            ports: "56000,56001,9000",
            status: "active",
            expires_at: 0,
            purge_after: 0,
            down_bytes: 1048576,
            up_bytes: 524288,
            traffic: [{date: "2026-08-28", down_bytes: 1024, up_bytes: 2048}],
            device_id: "dev1"
        } |
        .devices.dev1 = {device_id: "dev1", ip: "10.66.66.2"}
    ' "$database" >"$pending"
    chmod 0600 "$pending"
    mv "$pending" "$database"

    run_installer "$root" monitor >"$output"
    grep -Fq "Мониторинг TARVIS" "$output" ||
        fail "monitor не показал заголовок"
    grep -Fq "Клиенты: всего 1, активных 1" "$output" ||
        fail "monitor не показал агрегаты клиентов"
    grep -Fq "Трафик всего: ↓1.00 МиБ / ↑512.00 КиБ" "$output" ||
        fail "monitor не показал общий трафик"
    if grep -Eq "SafeOwnerPassword42|SECRET_HASH" "$output"; then
        fail "monitor раскрыл секреты"
    fi
    pass "monitor показывает безопасные агрегаты без секретов"
}

test_update_preserves_custom_runtime_defaults() {
    local sandbox root binary config unit
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/wdtt-server"
    config="$sandbox/initial.json"
    unit="$root/etc/systemd/system/wdtt.service"
    mkdir -p "$root"
    make_fake_binary "$binary" "11"
    make_config_with_settings \
        "$config" "SafeOwnerPassword42" "9.9.9.9" 25 "56100,56101,9100"

    run_installer "$root" install \
        --binary "$binary" \
        --config "$config" \
        --dtls-port 56100 \
        --wg-port 56101 \
        --client-port 9100 \
        --dns 9.9.9.9 \
        --max-passwords 25 \
        --yes >/dev/null
    make_fake_binary "$binary" "12"
    run_installer "$root" install --binary "$binary" --yes >/dev/null

    grep -Fq -- "-listen 0.0.0.0:56100" "$unit" ||
        fail "обновление сбросило нестандартный DTLS-порт"
    grep -Fq -- "-wg-port 56101" "$unit" ||
        fail "обновление сбросило нестандартный WG-порт"
    grep -Fq -- "-dns 9.9.9.9" "$unit" ||
        fail "обновление сбросило нестандартный DNS"
    [[ "$(jq -r '.default_ports' "$root/etc/wdtt/passwords.json")" == "56100,56101,9100" ]] ||
        fail "обновление изменило сохранённые порты"
    pass "обновление сохраняет нестандартные текущие параметры"
}

test_failed_update_restores_entire_config_tree() {
    local sandbox root binary config output protected_file before
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/wdtt-server"
    config="$sandbox/initial.json"
    output="$sandbox/output"
    mkdir -p "$root"
    make_fake_binary "$binary" "11"
    make_config "$config" "SafeOwnerPassword42"
    run_installer "$root" install --binary "$binary" --config "$config" --yes >/dev/null
    protected_file="$root/etc/wdtt/operator-state"
    printf '%s\n' "protected-runtime-state" >"$protected_file"
    chmod 0600 "$protected_file"
    before="$(sha256sum "$protected_file" | awk '{print $1}')"

    make_fake_binary "$binary" "12"
    expect_failure "$output" env \
        WDTT_INSTALLER_TEST_MODE=1 \
        WDTT_INSTALLER_TEST_ROOT="$root" \
        WDTT_INSTALLER_TEST_MUTATE_CONFIG=1 \
        WDTT_INSTALLER_TEST_FAIL_HEALTH=1 \
        "$INSTALLER" install --binary "$binary" --yes

    [[ "$(sha256sum "$protected_file" | awk '{print $1}')" == "$before" ]] ||
        fail "откат не восстановил дополнительный файл /etc/wdtt"
    [[ ! -e "$root/etc/wdtt/runtime-mutated" ]] ||
        fail "откат оставил файл, созданный новой версией"
    pass "откат восстанавливает весь /etc/wdtt"
}

test_interrupted_update_recovers_before_retry() {
    local sandbox root binary config output
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/wdtt-server"
    config="$sandbox/initial.json"
    output="$sandbox/output"
    mkdir -p "$root"
    make_fake_binary "$binary" "11"
    make_config "$config" "SafeOwnerPassword42"
    run_installer "$root" install --binary "$binary" --config "$config" --yes >/dev/null

    make_fake_binary "$binary" "12"
    expect_failure "$output" env \
        WDTT_INSTALLER_TEST_MODE=1 \
        WDTT_INSTALLER_TEST_ROOT="$root" \
        WDTT_INSTALLER_TEST_FAIL_AT=files_replaced \
        WDTT_INSTALLER_TEST_LEAVE_TRANSACTION=1 \
        "$INSTALLER" install --binary "$binary" --yes
    [[ -f "$root/var/lib/wdtt-server-installer/transaction" ]] ||
        fail "тест не оставил журнал транзакции"

    make_fake_binary "$binary" "13"
    run_installer "$root" install --binary "$binary" --yes >/dev/null
    [[ "$("$root/usr/local/bin/wdtt-server" --build-id)" == "13" ]] ||
        fail "повтор не завершил обновление после восстановления"
    [[ ! -e "$root/var/lib/wdtt-server-installer/transaction" ]] ||
        fail "после восстановления остался журнал"
    pass "прерванная транзакция автоматически восстанавливается"
}

test_parallel_installer_is_rejected() {
    local sandbox root binary config output locker lock_path lock_ready attempt
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/wdtt-server"
    config="$sandbox/initial.json"
    output="$sandbox/output"
    mkdir -p "$root"
    make_fake_binary "$binary" "11"
    make_config "$config" "SafeOwnerPassword42"
    run_installer "$root" install --binary "$binary" --config "$config" --yes >/dev/null
    lock_path="$root/var/lib/wdtt-server-installer/installer.lock"
    lock_ready="$sandbox/installer-lock-ready"

    (
        exec 8>"$lock_path"
        flock -x 8
        printf 'locked\n' >"$lock_ready"
        # Keep the lock long enough for slow/loaded CI hosts to reach the
        # competing invocation without turning this into a timing race.
        sleep 10
    ) &
    locker=$!
    for ((attempt = 0; attempt < 100; attempt++)); do
        [[ -f "$lock_ready" ]] && break
        kill -0 "$locker" 2>/dev/null ||
            fail "процесс проверки завершился до захвата блокировки"
        sleep 0.02
    done
    [[ -f "$lock_ready" ]] || fail "не удалось дождаться захвата блокировки"
    make_fake_binary "$binary" "12"
    expect_failure "$output" run_installer "$root" install --binary "$binary" --yes
    wait "$locker"
    grep -Fq "Другой экземпляр установщика" "$output" ||
        fail "нет понятной ошибки блокировки"
    pass "параллельный установщик отклоняется"
}

test_route_collision_is_rejected() {
    local sandbox root binary config output
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/wdtt-server"
    config="$sandbox/initial.json"
    output="$sandbox/output"
    mkdir -p "$root"
    make_fake_binary "$binary" "11"
    make_config "$config" "SafeOwnerPassword42"

    expect_failure "$output" env \
        WDTT_INSTALLER_TEST_MODE=1 \
        WDTT_INSTALLER_TEST_ROOT="$root" \
        WDTT_INSTALLER_TEST_ROUTE_TABLE="10.0.0.0/8 dev eth0" \
        "$INSTALLER" check --binary "$binary" --config "$config"
    grep -Fq "пересекается с внутренней подсетью" "$output" ||
        fail "нет ошибки о конфликте маршрута"
    pass "конфликт внутренней подсети отклоняется"
}

test_symlink_inside_config_is_rejected() {
    local sandbox root binary config output
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/wdtt-server"
    config="$sandbox/initial.json"
    output="$sandbox/output"
    mkdir -p "$root"
    make_fake_binary "$binary" "11"
    make_config "$config" "SafeOwnerPassword42"
    run_installer "$root" install --binary "$binary" --config "$config" --yes >/dev/null
    ln -s /tmp "$root/etc/wdtt/unsafe-link"
    make_fake_binary "$binary" "12"

    expect_failure "$output" run_installer "$root" install --binary "$binary" --yes
    grep -Fq "небезопасный объект" "$output" ||
        fail "нет ошибки о ссылке внутри конфигурации"
    [[ "$("$root/usr/local/bin/wdtt-server" --build-id)" == "11" ]] ||
        fail "проверка ссылки успела заменить бинарник"
    pass "символическая ссылка внутри /etc/wdtt отклоняется"
}

test_doctor_reports_healthy_install() {
    local sandbox root binary config output
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/wdtt-server"
    config="$sandbox/initial.json"
    output="$sandbox/output"
    mkdir -p "$root"
    make_fake_binary "$binary" "11"
    make_config "$config" "SafeOwnerPassword42"
    run_installer "$root" install --binary "$binary" --config "$config" --yes >/dev/null

    run_installer "$root" doctor >"$output"
    grep -Fq "Итог диагностики: ошибок 0" "$output" ||
        fail "doctor не подтвердил здоровую установку"
    pass "doctor проверяет здоровую установку без изменений"
}

test_firewall_opt_in_adds_only_dtls_rule() {
    local sandbox root binary config
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/wdtt-server"
    config="$sandbox/initial.json"
    mkdir -p "$root"
    make_fake_binary "$binary" "11"
    make_config "$config" "SafeOwnerPassword42"

    env \
        WDTT_INSTALLER_TEST_MODE=1 \
        WDTT_INSTALLER_TEST_ROOT="$root" \
        WDTT_INSTALLER_TEST_FIREWALL=ufw \
        "$INSTALLER" install \
        --binary "$binary" \
        --config "$config" \
        --firewall open \
        --yes >/dev/null

    [[ -f "$root/var/lib/wdtt-server-installer/.test-firewall-56000" ]] ||
        fail "отдельное согласие не добавило тестовое DTLS-правило"
    [[ ! -e "$root/var/lib/wdtt-server-installer/.test-firewall-56001" ]] ||
        fail "установщик открыл внутренний WG-порт"
    pass "firewall по отдельному согласию добавляет только публичный DTLS-порт"
}

test_firewall_default_does_not_change_rules() {
    local sandbox root binary config
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/wdtt-server"
    config="$sandbox/initial.json"
    mkdir -p "$root"
    make_fake_binary "$binary" "11"
    make_config "$config" "SafeOwnerPassword42"

    env \
        WDTT_INSTALLER_TEST_MODE=1 \
        WDTT_INSTALLER_TEST_ROOT="$root" \
        WDTT_INSTALLER_TEST_FIREWALL=ufw \
        "$INSTALLER" install \
        --binary "$binary" \
        --config "$config" \
        --yes >/dev/null

    [[ ! -e "$root/var/lib/wdtt-server-installer/.test-firewall-56000" ]] ||
        fail "режим по умолчанию изменил firewall"
    pass "firewall по умолчанию остаётся без изменений"
}

test_firewall_rule_rolls_back_on_failure() {
    local sandbox root binary config output
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/wdtt-server"
    config="$sandbox/initial.json"
    output="$sandbox/output"
    mkdir -p "$root"
    make_fake_binary "$binary" "11"
    make_config "$config" "SafeOwnerPassword42"

    expect_failure "$output" env \
        WDTT_INSTALLER_TEST_MODE=1 \
        WDTT_INSTALLER_TEST_ROOT="$root" \
        WDTT_INSTALLER_TEST_FIREWALL=ufw \
        WDTT_INSTALLER_TEST_FAIL_AT=firewall_applied \
        "$INSTALLER" install \
        --binary "$binary" \
        --config "$config" \
        --firewall open \
        --yes

    [[ ! -e "$root/var/lib/wdtt-server-installer/.test-firewall-56000" ]] ||
        fail "откат оставил добавленное firewall-правило"
    [[ ! -e "$root/usr/local/bin/wdtt-server" ]] ||
        fail "откат firewall-ошибки оставил бинарник первой установки"
    pass "добавленное firewall-правило входит в транзакционный откат"
}

test_partial_first_replacement_rolls_back() {
    local sandbox root binary config output
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/wdtt-server"
    config="$sandbox/initial.json"
    output="$sandbox/output"
    mkdir -p "$root"
    make_fake_binary "$binary" "11"
    make_config "$config" "SafeOwnerPassword42"

    expect_failure "$output" env \
        WDTT_INSTALLER_TEST_MODE=1 \
        WDTT_INSTALLER_TEST_ROOT="$root" \
        WDTT_INSTALLER_TEST_FAIL_AT=binary_replaced \
        "$INSTALLER" install \
        --binary "$binary" \
        --config "$config" \
        --yes

    [[ ! -e "$root/usr/local/bin/wdtt-server" ]] ||
        fail "частичный откат оставил бинарник"
    [[ ! -e "$root/etc/systemd/system/wdtt.service" ]] ||
        fail "частичный откат оставил unit"
    [[ ! -e "$root/var/lib/wdtt-server-installer/transaction" ]] ||
        fail "частичный откат оставил журнал"
    run_installer "$root" install \
        --binary "$binary" \
        --config "$config" \
        --dry-run >/dev/null ||
        fail "после частичного отката нельзя повторить установку"
    pass "частичная замена первого файла безопасно откатывается"
}

test_owned_update_applies_selected_settings_atomically() {
    local sandbox root binary config database unit
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/wdtt-server"
    config="$sandbox/initial.json"
    database="$root/etc/wdtt/passwords.json"
    unit="$root/etc/systemd/system/wdtt.service"
    mkdir -p "$root"
    make_fake_binary "$binary" "11"
    make_config "$config" "SafeOwnerPassword42"
    run_installer "$root" install --binary "$binary" --config "$config" --yes >/dev/null

    make_fake_binary "$binary" "12"
    run_installer "$root" install \
        --binary "$binary" \
        --dtls-port 56200 \
        --wg-port 56201 \
        --client-port 9200 \
        --dns 9.9.9.9 \
        --max-passwords 75 \
        --migrate-ports \
        --yes >/dev/null

    grep -Fq -- "-listen 0.0.0.0:56200" "$unit" ||
        fail "новый DTLS-порт не попал в unit"
    grep -Fq -- "-wg-port 56201" "$unit" ||
        fail "новый WG-порт не попал в unit"
    [[ "$(jq -r '.default_ports' "$database")" == "56200,56201,9200" ]] ||
        fail "новые порты не попали в базу"
    [[ "$(jq -r '.dns' "$database")" == "9.9.9.9" ]] ||
        fail "новый DNS не попал в базу"
    [[ "$(jq -r '.max_passwords' "$database")" == "75" ]] ||
        fail "новый лимит не попал в базу"
    pass "выбранные настройки обновляются вместе с транзакцией"
}

test_existing_firewall_rule_survives_rollback() {
    local sandbox root binary config output rule
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/wdtt-server"
    config="$sandbox/initial.json"
    output="$sandbox/output"
    rule="$root/var/lib/wdtt-server-installer/.test-firewall-56000"
    mkdir -p "$root"
    make_fake_binary "$binary" "11"
    make_config "$config" "SafeOwnerPassword42"
    run_installer "$root" install --binary "$binary" --config "$config" --yes >/dev/null
    : >"$rule"

    make_fake_binary "$binary" "12"
    expect_failure "$output" env \
        WDTT_INSTALLER_TEST_MODE=1 \
        WDTT_INSTALLER_TEST_ROOT="$root" \
        WDTT_INSTALLER_TEST_FIREWALL=ufw \
        WDTT_INSTALLER_TEST_FAIL_AT=firewall_applied \
        "$INSTALLER" install \
        --binary "$binary" \
        --firewall open \
        --yes

    [[ -f "$rule" ]] ||
        fail "откат удалил существовавшее до транзакции firewall-правило"
    [[ "$("$root/usr/local/bin/wdtt-server" --build-id)" == "11" ]] ||
        fail "откат не восстановил прежний бинарник"
    pass "откат не удаляет существующее firewall-правило"
}

test_identical_repeat_is_noop() {
    local sandbox root binary config output unit_before database_before service_before
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/wdtt-server"
    config="$sandbox/initial.json"
    output="$sandbox/output"
    mkdir -p "$root"
    make_fake_binary "$binary" "11"
    make_config "$config" "SafeOwnerPassword42"
    run_installer "$root" install --binary "$binary" --config "$config" --yes >/dev/null
    unit_before="$(sha256sum "$root/etc/systemd/system/wdtt.service" | awk '{print $1}')"
    database_before="$(sha256sum "$root/etc/wdtt/passwords.json" | awk '{print $1}')"
    service_before="$(stat -c '%y' "$root/var/lib/wdtt-server-installer/.test-service-active")"

    run_installer "$root" install --binary "$binary" --yes >"$output"

    grep -Fq "Установка уже актуальна" "$output" ||
        fail "повтор не сообщил об актуальной установке"
    grep -Fq "изменений и перезапуска не будет" "$output" ||
        fail "повтор не подтвердил no-op"
    [[ "$(sha256sum "$root/etc/systemd/system/wdtt.service" | awk '{print $1}')" == "$unit_before" ]] ||
        fail "no-op изменил unit"
    [[ "$(sha256sum "$root/etc/wdtt/passwords.json" | awk '{print $1}')" == "$database_before" ]] ||
        fail "no-op изменил базу"
    [[ "$(stat -c '%y' "$root/var/lib/wdtt-server-installer/.test-service-active")" == "$service_before" ]] ||
        fail "no-op перезапустил службу"
    [[ ! -d "$root/var/lib/wdtt-server-installer/backups" ]] ||
        fail "no-op создал резервную копию"

    run_installer "$root" check --binary "$binary" >"$output"
    grep -Fq "обновление не требуется" "$output" ||
        fail "check не распознал актуальную установку"
    pass "идентичный повтор завершается без изменений и перезапуска"
}

test_enabled_but_stopped_service_is_repaired() {
    local sandbox root binary config
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/wdtt-server"
    config="$sandbox/initial.json"
    mkdir -p "$root"
    make_fake_binary "$binary" "11"
    make_config "$config" "SafeOwnerPassword42"
    run_installer "$root" install --binary "$binary" --config "$config" --yes >/dev/null
    rm -f "$root/var/lib/wdtt-server-installer/.test-service-active"

    run_installer "$root" install --binary "$binary" --yes >/dev/null

    [[ -f "$root/var/lib/wdtt-server-installer/.test-service-active" ]] ||
        fail "повтор не запустил включённую, но остановившуюся службу"
    find "$root/var/lib/wdtt-server-installer/backups" -mindepth 1 -maxdepth 1 \
        -type d | grep -q . ||
        fail "восстановление службы прошло вне транзакции"
    pass "включённая, но остановившаяся служба восстанавливается"
}

test_disabled_and_stopped_service_remains_noop() {
    local sandbox root binary config output
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/wdtt-server"
    config="$sandbox/initial.json"
    output="$sandbox/output"
    mkdir -p "$root"
    make_fake_binary "$binary" "11"
    make_config "$config" "SafeOwnerPassword42"
    run_installer "$root" install --binary "$binary" --config "$config" --yes >/dev/null
    rm -f \
        "$root/var/lib/wdtt-server-installer/.test-service-active" \
        "$root/var/lib/wdtt-server-installer/.test-service-enabled"

    run_installer "$root" install --binary "$binary" --yes >"$output"

    grep -Fq "служба остановлена и отключена" "$output" ||
        fail "no-op не объяснил сохранённое состояние службы"
    [[ ! -e "$root/var/lib/wdtt-server-installer/.test-service-active" ]] ||
        fail "no-op самовольно запустил отключённую службу"
    [[ ! -d "$root/var/lib/wdtt-server-installer/backups" ]] ||
        fail "no-op отключённой службы создал backup"
    pass "явно отключённая служба остаётся остановленной без обновления"
}

test_installer_version_difference_triggers_update() {
    local sandbox root binary config output ownership
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/wdtt-server"
    config="$sandbox/initial.json"
    output="$sandbox/output"
    ownership="$root/var/lib/wdtt-server-installer/ownership"
    mkdir -p "$root"
    make_fake_binary "$binary" "11"
    make_config "$config" "SafeOwnerPassword42"
    run_installer "$root" install --binary "$binary" --config "$config" --yes >/dev/null
    sed -i 's/^installer_version=.*/installer_version=0.2.0/' "$ownership"

    run_installer "$root" install --binary "$binary" --yes >"$output"

    grep -Fq "установщик:  $TEST_INSTALLER_VERSION" "$output" ||
        fail "план не показал версию запущенного установщика"
    grep -Fq "установлен:  0.2.0" "$output" ||
        fail "план не показал прежнюю установленную версию"
    grep -Fxq "installer_version=$TEST_INSTALLER_VERSION" "$ownership" ||
        fail "повтор не обновил версию в метке владения"
    find "$root/var/lib/wdtt-server-installer/backups" -mindepth 1 -maxdepth 1 \
        -type d | grep -q . ||
        fail "различие версий ошибочно обработано как no-op"

    run_installer "$root" status >"$output"
    grep -Fq "Версия этого установщика: $TEST_INSTALLER_VERSION" "$output" ||
        fail "status не показывает версию файла"
    grep -Fq "Установлено версией: $TEST_INSTALLER_VERSION" "$output" ||
        fail "status не показывает установленную версию"
    grep -Fq "Версии установщика: совпадают" "$output" ||
        fail "status не сравнивает версии"
    pass "различие версий установщика видно и запускает обновление"
}

test_rejects_incompatible_server_version() {
    local sandbox root binary config output
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/wdtt-server"
    config="$sandbox/initial.json"
    output="$sandbox/output"
    mkdir -p "$root"
    make_fake_binary "$binary" "old-build" "14"
    make_config "$config" "SafeOwnerPassword42"

    expect_failure "$output" run_installer "$root" check --binary "$binary" --config "$config"
    grep -Fq "Поддерживается wdtt-server версии $WDTT_SERVER_VERSION" "$output" ||
        fail "несовместимая версия сервера отклонена без понятной ошибки"
    pass "несовместимая версия wdtt-server отклоняется"
}

test_network_preflight_requires_nat_and_default_route() {
    local sandbox root binary config output
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/wdtt-server"
    config="$sandbox/initial.json"
    output="$sandbox/output"
    mkdir -p "$root"
    make_fake_binary "$binary" "11"
    make_config "$config" "SafeOwnerPassword42"

    expect_failure "$output" env \
        WDTT_INSTALLER_TEST_MODE=1 \
        WDTT_INSTALLER_TEST_ROOT="$root" \
        WDTT_INSTALLER_TEST_NO_NAT_BACKEND=1 \
        "$INSTALLER" check --binary "$binary" --config "$config"
    grep -Fq "iptables или nftables" "$output" ||
        fail "нет понятной ошибки об отсутствии NAT-механизма"

    expect_failure "$output" env \
        WDTT_INSTALLER_TEST_MODE=1 \
        WDTT_INSTALLER_TEST_ROOT="$root" \
        WDTT_INSTALLER_TEST_NO_DEFAULT_ROUTE=1 \
        "$INSTALLER" check --binary "$binary" --config "$config"
    grep -Fq "IPv4-маршрут по умолчанию" "$output" ||
        fail "нет понятной ошибки об отсутствии IPv4-маршрута по умолчанию"
    pass "предварительная проверка требует NAT-механизм и IPv4-маршрут по умолчанию"
}

test_nested_database_corruption_blocks_update() {
    local sandbox root binary config database pending output
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/wdtt-server"
    config="$sandbox/initial.json"
    database="$root/etc/wdtt/passwords.json"
    pending="$sandbox/database.json"
    output="$sandbox/output"
    mkdir -p "$root"
    make_fake_binary "$binary" "11"
    make_config "$config" "SafeOwnerPassword42"
    run_installer "$root" install --binary "$binary" --config "$config" --yes >/dev/null

    jq '.passwords.broken = {expires_at: "not-a-number"}' "$database" >"$pending"
    chmod 0600 "$pending"
    mv "$pending" "$database"
    make_fake_binary "$binary" "12"

    expect_failure "$output" run_installer "$root" install --binary "$binary" --yes
    grep -Fq "некорректную или несовместимую структуру" "$output" ||
        fail "повреждение вложенной записи базы не объяснено"
    [[ "$("$root/usr/local/bin/wdtt-server" --build-id)" == "11" ]] ||
        fail "проверка повреждённой базы успела заменить сервер"
    pass "повреждение вложенной структуры базы блокирует обновление"
}

test_missing_wg_keys_blocks_update() {
    local sandbox root binary config output
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/wdtt-server"
    config="$sandbox/initial.json"
    output="$sandbox/output"
    mkdir -p "$root"
    make_fake_binary "$binary" "11"
    make_config "$config" "SafeOwnerPassword42"
    run_installer "$root" install --binary "$binary" --config "$config" --yes >/dev/null
    rm -f "$root/etc/wdtt/wg-keys.dat"
    make_fake_binary "$binary" "12"

    expect_failure "$output" run_installer "$root" install --binary "$binary" --yes
    grep -Fq "WireGuard-ключи отсутствуют" "$output" ||
        fail "нет понятной ошибки об отсутствующих WG-ключах"
    [[ "$("$root/usr/local/bin/wdtt-server" --build-id)" == "11" ]] ||
        fail "обновление без WG-ключей изменило бинарник"
    pass "обновление без сохранённых WG-ключей запрещено"
}

test_port_change_requires_explicit_migration() {
    local sandbox root binary config output
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/wdtt-server"
    config="$sandbox/initial.json"
    output="$sandbox/output"
    mkdir -p "$root"
    make_fake_binary "$binary" "11"
    make_config "$config" "SafeOwnerPassword42"
    run_installer "$root" install --binary "$binary" --config "$config" --yes >/dev/null
    make_fake_binary "$binary" "12"

    expect_failure "$output" run_installer "$root" install \
        --binary "$binary" \
        --dtls-port 56200 \
        --wg-port 56201 \
        --client-port 9200 \
        --yes
    grep -Fq "требует явного --migrate-ports" "$output" ||
        fail "смена портов не потребовала явной миграции"
    pass "смена портов требует явного подтверждения миграции"
}

test_port_migration_updates_owner_and_clients() {
    local sandbox root binary config database pending
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/wdtt-server"
    config="$sandbox/initial.json"
    database="$root/etc/wdtt/passwords.json"
    pending="$sandbox/database.json"
    mkdir -p "$root"
    make_fake_binary "$binary" "11"
    make_config "$config" "SafeOwnerPassword42"
    run_installer "$root" install --binary "$binary" --config "$config" --yes >/dev/null

    jq '
        .admin_profile = {
            workers_per_hash: 16,
            protocol: "udp",
            listen_port: 9000,
            ports: "56000,56001,9000"
        } |
        .passwords.client = {
            expires_at: 0,
            ports: "56000,56001,9000"
        }
    ' "$database" >"$pending"
    chmod 0600 "$pending"
    mv "$pending" "$database"
    make_fake_binary "$binary" "12"

    run_installer "$root" install \
        --binary "$binary" \
        --dtls-port 56200 \
        --wg-port 56201 \
        --client-port 9200 \
        --migrate-ports \
        --yes >/dev/null

    [[ "$(jq -r '.default_ports' "$database")" == "56200,56201,9200" ]] ||
        fail "default_ports не мигрированы"
    [[ "$(jq -r '.admin_profile.ports' "$database")" == "56200,56201,9200" &&
        "$(jq -r '.admin_profile.listen_port' "$database")" == "9200" ]] ||
        fail "порты владельца не мигрированы"
    [[ "$(jq -r '.passwords.client.ports' "$database")" == "56200,56201,9200" ]] ||
        fail "порты клиента не мигрированы"
    pass "миграция обновляет default, владельца и клиентские ссылки"
}

test_network_health_failure_rolls_back() {
    local sandbox root binary config output
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/wdtt-server"
    config="$sandbox/initial.json"
    output="$sandbox/output"
    mkdir -p "$root"
    make_fake_binary "$binary" "11"
    make_config "$config" "SafeOwnerPassword42"

    expect_failure "$output" env \
        WDTT_INSTALLER_TEST_MODE=1 \
        WDTT_INSTALLER_TEST_ROOT="$root" \
        WDTT_INSTALLER_TEST_FAIL_NETWORK_HEALTH=1 \
        "$INSTALLER" install --binary "$binary" --config "$config" --yes
    [[ ! -e "$root/usr/local/bin/wdtt-server" &&
        ! -e "$root/etc/systemd/system/wdtt.service" &&
        ! -e "$root/var/lib/wdtt-server-installer/network-runtime.sh" ]] ||
        fail "сетевая проверка оставила частичную установку"
    pass "ошибка сетевой проверки полностью откатывает установку"
}

test_tampered_backup_manifest_blocks_recovery() {
    local sandbox root binary config output backup
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/wdtt-server"
    config="$sandbox/initial.json"
    output="$sandbox/output"
    mkdir -p "$root"
    make_fake_binary "$binary" "11"
    make_config "$config" "SafeOwnerPassword42"
    run_installer "$root" install --binary "$binary" --config "$config" --yes >/dev/null
    make_fake_binary "$binary" "12"

    expect_failure "$output" env \
        WDTT_INSTALLER_TEST_MODE=1 \
        WDTT_INSTALLER_TEST_ROOT="$root" \
        WDTT_INSTALLER_TEST_FAIL_AT=files_replaced \
        WDTT_INSTALLER_TEST_LEAVE_TRANSACTION=1 \
        "$INSTALLER" install --binary "$binary" --yes
    backup="$(
        find "$root/var/lib/wdtt-server-installer/backups" \
            -mindepth 1 -maxdepth 1 -type d | head -n 1
    )"
    [[ -n "$backup" && -f "$backup/MANIFEST" ]] ||
        fail "тест не создал манифест резервной копии"
    printf '\n' >>"$backup/config/passwords.json"

    expect_failure "$output" run_installer "$root" install --binary "$binary" --yes
    grep -Fq "резервная копия не прошла проверку" "$output" ||
        fail "повреждённый backup отклонён без понятной ошибки"
    [[ -f "$root/var/lib/wdtt-server-installer/transaction" ]] ||
        fail "журнал удалён несмотря на повреждённый backup"
    pass "повреждение манифеста или backup блокирует восстановление"
}

test_database_larger_than_old_limit_is_accepted() {
    local sandbox root binary config database pending
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/wdtt-server"
    config="$sandbox/initial.json"
    database="$root/etc/wdtt/passwords.json"
    pending="$sandbox/database.json"
    mkdir -p "$root"
    make_fake_binary "$binary" "11"
    make_config "$config" "SafeOwnerPassword42"
    run_installer "$root" install --binary "$binary" --config "$config" --yes >/dev/null

    jq '.passwords.large = {expires_at: 0, label: ("x" * 6000000)}' \
        "$database" >"$pending"
    chmod 0600 "$pending"
    mv "$pending" "$database"
    (( $(stat -c '%s' "$database") > 5 * 1024 * 1024 )) ||
        fail "тестовая база не превысила старый лимит"

    run_installer "$root" check --binary "$binary" >/dev/null
    pass "валидная база больше 5 МиБ принимается"
}

test_owned_firewall_rule_moves_with_port() {
    local sandbox root binary config firewall_state
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/wdtt-server"
    config="$sandbox/initial.json"
    firewall_state="$root/var/lib/wdtt-server-installer/firewall-state"
    mkdir -p "$root"
    make_fake_binary "$binary" "11"
    make_config "$config" "SafeOwnerPassword42"

    WDTT_INSTALLER_TEST_MODE=1 \
        WDTT_INSTALLER_TEST_ROOT="$root" \
        WDTT_INSTALLER_TEST_FIREWALL=ufw \
        "$INSTALLER" install \
        --binary "$binary" \
        --config "$config" \
        --firewall open \
        --yes >/dev/null
    [[ -f "$root/var/lib/wdtt-server-installer/.test-firewall-56000" &&
        -f "$firewall_state" ]] ||
        fail "первое собственное firewall-правило не записано"

    make_fake_binary "$binary" "12"
    WDTT_INSTALLER_TEST_MODE=1 \
        WDTT_INSTALLER_TEST_ROOT="$root" \
        WDTT_INSTALLER_TEST_FIREWALL=ufw \
        "$INSTALLER" install \
        --binary "$binary" \
        --dtls-port 56200 \
        --wg-port 56201 \
        --client-port 9200 \
        --migrate-ports \
        --firewall open \
        --yes >/dev/null

    [[ ! -e "$root/var/lib/wdtt-server-installer/.test-firewall-56000" &&
        -f "$root/var/lib/wdtt-server-installer/.test-firewall-56200" ]] ||
        fail "собственное firewall-правило не перенесено на новый порт"
    grep -Fxq "port=56200" "$firewall_state" ||
        fail "новый собственный firewall-порт не сохранён"
    pass "собственное firewall-правило переносится вместе с DTLS-портом"
}

test_managed_file_permissions_are_checked() {
    local sandbox root binary config output
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/wdtt-server"
    config="$sandbox/initial.json"
    output="$sandbox/check.out"
    mkdir -p "$root"
    make_fake_binary "$binary" "11"
    make_config "$config" "SafeOwnerPassword42"
    run_installer "$root" install --binary "$binary" --config "$config" --yes >/dev/null

    chmod 0666 "$root/etc/systemd/system/wdtt.service"
    expect_failure "$output" run_installer "$root" check --binary "$binary"
    grep -Fq "небезопасный тип, права, владельца или hardlink" "$output" ||
        fail "check не объяснил небезопасные права управляемого unit"
    pass "check блокирует обновление при небезопасных правах управляемых файлов"
}

test_firewall_port_migration_rollback_restores_old_rule() {
    local sandbox root binary config output firewall_state
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/wdtt-server"
    config="$sandbox/initial.json"
    output="$sandbox/update.out"
    firewall_state="$root/var/lib/wdtt-server-installer/firewall-state"
    mkdir -p "$root"
    make_fake_binary "$binary" "11"
    make_config "$config" "SafeOwnerPassword42"

    WDTT_INSTALLER_TEST_MODE=1 \
        WDTT_INSTALLER_TEST_ROOT="$root" \
        WDTT_INSTALLER_TEST_FIREWALL=ufw \
        "$INSTALLER" install \
        --binary "$binary" \
        --config "$config" \
        --firewall open \
        --yes >/dev/null

    make_fake_binary "$binary" "12"
    expect_failure "$output" env \
        WDTT_INSTALLER_TEST_MODE=1 \
        WDTT_INSTALLER_TEST_ROOT="$root" \
        WDTT_INSTALLER_TEST_FIREWALL=ufw \
        WDTT_INSTALLER_TEST_FAIL_AT=firewall_applied \
        "$INSTALLER" install \
        --binary "$binary" \
        --dtls-port 56300 \
        --wg-port 56301 \
        --client-port 9300 \
        --migrate-ports \
        --firewall open \
        --yes

    [[ -f "$root/var/lib/wdtt-server-installer/.test-firewall-56000" &&
        ! -e "$root/var/lib/wdtt-server-installer/.test-firewall-56300" ]] ||
        fail "откат миграции firewall не вернул старое правило"
    grep -Fxq "port=56000" "$firewall_state" ||
        fail "откат миграции firewall не вернул прежнее состояние владения"
    [[ "$(jq -r '.default_ports' "$root/etc/wdtt/passwords.json")" == "56000,56001,9000" ]] ||
        fail "откат миграции firewall не вернул прежние порты базы"
    pass "откат миграции порта возвращает прежнее firewall-правило"
}

test_interrupted_restore_can_resume() {
    local sandbox root binary config output
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/wdtt-server"
    config="$sandbox/initial.json"
    output="$sandbox/recovery.out"
    mkdir -p "$root"
    make_fake_binary "$binary" "11"
    make_config "$config" "SafeOwnerPassword42"
    run_installer "$root" install --binary "$binary" --config "$config" --yes >/dev/null

    make_fake_binary "$binary" "12"
    expect_failure "$output" env \
        WDTT_INSTALLER_TEST_MODE=1 \
        WDTT_INSTALLER_TEST_ROOT="$root" \
        WDTT_INSTALLER_TEST_FAIL_AT=files_replaced \
        WDTT_INSTALLER_TEST_LEAVE_TRANSACTION=1 \
        "$INSTALLER" install --binary "$binary" --yes

    make_fake_binary "$binary" "13"
    expect_failure "$output" env \
        WDTT_INSTALLER_TEST_MODE=1 \
        WDTT_INSTALLER_TEST_ROOT="$root" \
        WDTT_INSTALLER_TEST_FAIL_RESTORE_AFTER_CONFIG_MOVE=1 \
        "$INSTALLER" install --binary "$binary" --yes
    [[ -f "$root/var/lib/wdtt-server-installer/transaction" ]] ||
        fail "оборванное восстановление потеряло журнал"

    run_installer "$root" install --binary "$binary" --yes >/dev/null
    [[ "$("$root/usr/local/bin/wdtt-server" --build-id)" == "13" ]] ||
        fail "повтор не продолжил оборванное восстановление и обновление"
    [[ ! -e "$root/var/lib/wdtt-server-installer/transaction" ]] ||
        fail "после повторного восстановления остался журнал"
    [[ -z "$(find "$root/var/lib/wdtt-server-installer/backups" \
        -mindepth 2 -name failed-config -print -quit)" ]] ||
        fail "в подписанную резервную копию попало временное состояние"
    pass "оборванный откат безопасно продолжается следующим запуском"
}

test_state_directory_permissions_are_checked() {
    local sandbox root binary config output
    new_sandbox
    sandbox="$NEW_SANDBOX"
    root="$sandbox/root"
    binary="$sandbox/wdtt-server"
    config="$sandbox/initial.json"
    output="$sandbox/check.out"
    mkdir -p "$root"
    make_fake_binary "$binary" "11"
    make_config "$config" "SafeOwnerPassword42"
    run_installer "$root" install --binary "$binary" --config "$config" --yes >/dev/null

    chmod 0755 "$root/var/lib/wdtt-server-installer"
    expect_failure "$output" run_installer "$root" check --binary "$binary"
    grep -Fq "неизвестная или незавершённая установка" "$output" ||
        fail "небезопасный каталог состояния не перевёл установку в fail-closed"
    pass "небезопасные права каталога состояния блокируют действия"
}

test_shared_app_lock_blocks_manual_adoption() {
    local root binary output unit_before
    new_sandbox; root="$NEW_SANDBOX/root"; binary="$NEW_SANDBOX/server"; output="$NEW_SANDBOX/output"
    mkdir -p "$root/run/lock"; make_fake_binary "$binary" shared-lock
    make_android_deploy_install "$root" "$binary" SyntheticOwnerPassword42
    unit_before="$(sha256sum "$root/etc/systemd/system/wdtt.service")"
    (
        exec 8>"$root/run/lock/wdtt-plus-update.lock"; flock -n 8
        expect_failure "$output" run_installer "$root" adopt-android --binary "$binary" --yes
    )
    grep -Fq 'Другая операция Android, Windows' "$output" || fail "общая блокировка не объяснена"
    [[ "$(sha256sum "$root/etc/systemd/system/wdtt.service")" == "$unit_before" ]] || fail "занятая блокировка не защитила unit"
    [[ ! -e "$root/var/lib/wdtt-server-installer/ownership" ]] || fail "занятая блокировка позволила сменить владельца"
    run_installer "$root" adopt-android --binary "$binary" --yes >/dev/null
    pass "общая блокировка приложения запрещает передачу, а после освобождения не мешает ей"
}

test_pending_app_transaction_blocks_manual_adoption() {
    local root binary output state
    new_sandbox; root="$NEW_SANDBOX/root"; binary="$NEW_SANDBOX/server"; output="$NEW_SANDBOX/output"
    mkdir -p "$root/var/tmp/wdtt-plus-update-backup"; make_fake_binary "$binary" pending-app
    make_android_deploy_install "$root" "$binary" SyntheticOwnerPassword42
    for state in preparing prepared applying rolling_back committed corrupt; do
        printf '%s\n' "$state" >"$root/var/tmp/wdtt-plus-update-backup/state"
        expect_failure "$output" run_installer "$root" adopt-android --binary "$binary" --yes
        grep -Fq 'незавершённая транзакция Android/Windows' "$output" || fail "состояние приложения $state не блокирует передачу"
        [[ "$(cat "$root/var/tmp/wdtt-plus-update-backup/state")" == "$state" ]] || fail "изменена чужая страховочная копия"
        [[ ! -e "$root/var/lib/wdtt-server-installer/ownership" ]] || fail "изменён владелец при чужой транзакции"
    done
    pass "все незавершённые состояния приложения требуют восстановления перед ручной передачей"
}

test_newer_installed_server_cannot_be_downgraded() {
    local root binary initial output
    new_sandbox; root="$NEW_SANDBOX/root"; binary="$NEW_SANDBOX/server"; initial="$NEW_SANDBOX/initial.json"; output="$NEW_SANDBOX/output"
    mkdir -p "$root"; make_fake_binary "$binary" normal; make_config "$initial" SyntheticOwnerPassword42
    run_installer "$root" install --binary "$binary" --config "$initial" --yes >/dev/null
    make_fake_binary "$root/usr/local/bin/wdtt-server" newer "$((WDTT_SERVER_VERSION + 1))"
    expect_failure "$output" run_installer "$root" install --binary "$binary" --yes
    grep -Fq 'понижение версии запрещено' "$output" || fail "новый сервер не защищён от понижения"
    [[ "$("$root/usr/local/bin/wdtt-server" --version)" == "$((WDTT_SERVER_VERSION + 1))" ]] || fail "новый сервер заменён"
    pass "ручной установщик не понижает версию установленного сервера"
}

test_legacy_unmarked_data_only_is_adopted_without_loss() {
    local root binary database_before keys_before
    new_sandbox; root="$NEW_SANDBOX/root"; binary="$NEW_SANDBOX/server"
    mkdir -p "$root"; make_fake_binary "$binary" legacy-data
    make_preserved_android_data "$root" SyntheticOwnerPassword42
    rm -f "$root/etc/wdtt/.android-deploy-preserved" "$root/etc/wdtt/operator-state"
    database_before="$(sha256sum "$root/etc/wdtt/passwords.json")"; keys_before="$(sha256sum "$root/etc/wdtt/wg-keys.dat")"
    run_installer "$root" adopt-android --binary "$binary" --yes >/dev/null
    [[ "$(sha256sum "$root/etc/wdtt/passwords.json")" == "$database_before" && "$(sha256sum "$root/etc/wdtt/wg-keys.dat")" == "$keys_before" ]] || fail "старые сохранённые данные изменены"
    pass "строго распознанные старые данные без маркера восстанавливаются без потерь"
}


wait_fixture_file() {
    local path="$1" deadline=$((SECONDS + 20))
    until [[ -e "$path" ]]; do
        [[ "$SECONDS" -lt "$deadline" ]] || fail "операция не достигла контрольной точки"
        sleep 0.05
    done
}

test_detached_update_survives_terminal_loss() {
    local sandbox root binary config pid deadline attempt state runtime
    new_sandbox; sandbox="$NEW_SANDBOX"; root="$sandbox/root"
    binary="$sandbox/server"; config="$sandbox/config.json"
    mkdir -p "$root"
    make_fake_binary "$binary" old; make_config "$config" SyntheticOwnerPassword42
    run_installer "$root" install --binary "$binary" --config "$config" --yes >/dev/null
    cp "$root/etc/wdtt/wg-keys.dat" "$sandbox/keys-before"
    cp "$root/etc/wdtt/passwords.json" "$sandbox/database-before"
    make_fake_binary "$binary" updated
    setsid env WDTT_INSTALLER_TEST_MODE=1 WDTT_INSTALLER_TEST_ROOT="$root" \
        WDTT_INSTALLER_TEST_PAUSE_AT=backup_complete \
        "$INSTALLER" install --binary "$binary" --yes >"$sandbox/output" 2>&1 &
    pid=$!
    wait_fixture_file "$root/.operation-paused"
    kill -KILL -- "-$pid"
    wait "$pid" 2>/dev/null || true
    rm -f "$root/.operation-paused"
    deadline=$((SECONDS + 20))
    until [[ "$("$root/usr/local/bin/wdtt-server" --build-id)" == updated &&
        -f "$root/var/lib/wdtt-server-installer/.test-service-active" &&
        ! -e "$root/var/lib/wdtt-server-installer/transaction" ]]; do
        [[ "$SECONDS" -lt "$deadline" ]] || fail "самостоятельное обновление не завершилось после обрыва терминала"
        sleep 0.05
    done
    cmp -s "$sandbox/keys-before" "$root/etc/wdtt/wg-keys.dat" || fail "обрыв изменил ключи"
    cmp -s "$sandbox/database-before" "$root/etc/wdtt/passwords.json" || fail "обрыв изменил базу"
    runtime="$REPOSITORY_ROOT/app/src/main/assets/server-operation"
    attempt="$(cat "$root/var/lib/wdtt-server-installer/update-runtime/active")"
    # A reboot after commit must retain the successful new installation.
    "$runtime" --test-root "$root" boot
    [[ "$("$root/usr/local/bin/wdtt-server" --build-id)" == updated ]] || fail "завершённое обновление ошибочно откатилось"
    pass "сервер завершает обновление без терминала и сохраняет результат после перезагрузки"
}

test_killed_update_recovers_full_backup_at_boot() {
    local sandbox root binary config pid state runtime deadline
    new_sandbox; sandbox="$NEW_SANDBOX"; root="$sandbox/root"
    binary="$sandbox/server"; config="$sandbox/config.json"
    mkdir -p "$root"
    make_fake_binary "$binary" old; make_config "$config" SyntheticOwnerPassword42
    run_installer "$root" install --binary "$binary" --config "$config" --yes >/dev/null
    cp -a "$root/etc/wdtt" "$sandbox/before"
    make_fake_binary "$binary" interrupted
    setsid env WDTT_INSTALLER_TEST_MODE=1 WDTT_INSTALLER_TEST_ROOT="$root" \
        WDTT_INSTALLER_TEST_PAUSE_AT=files_replaced \
        "$INSTALLER" install --binary "$binary" --yes >"$sandbox/output" 2>&1 &
    pid=$!
    wait_fixture_file "$root/.operation-paused"
    state="$root/var/lib/wdtt-server-installer/update-runtime/$(cat "$root/var/lib/wdtt-server-installer/update-runtime/active")/state.json"
    python3 - "$state" <<'KILL_FIXTURE_OPERATION'
import json,os,signal,sys
state=json.load(open(sys.argv[1]))
for name in ['child','worker']:
    pid=state[name+'_pid']
    try:
        fields=open('/proc/%d/stat'%pid).read().rsplit(')',1)[1].split()
        if fields[19]==state[name+'_start']:os.killpg(pid,signal.SIGKILL)
    except (FileNotFoundError,ProcessLookupError):pass
KILL_FIXTURE_OPERATION
    runtime="$REPOSITORY_ROOT/app/src/main/assets/server-operation"
    "$runtime" --test-root "$root" boot
    wait "$pid" 2>/dev/null || true
    [[ "$("$root/usr/local/bin/wdtt-server" --build-id)" == old ]] || fail "аварийный процесс не вернул прежний бинарник"
    diff -qr "$sandbox/before" "$root/etc/wdtt" >/dev/null || fail "аварийное восстановление изменило прежнюю конфигурацию"
    [[ -f "$root/var/lib/wdtt-server-installer/.test-service-active" ]] || fail "прежняя служба не запустилась"
    [[ ! -e "$root/var/lib/wdtt-server-installer/transaction" ]] || fail "проверенное восстановление не сняло блокировку"
    pass "авария во время замены файлов восстанавливает бинарник, всю базу, ключи и службу без клиента"
}

test_install_update_and_restore_do_not_need_python() {
    local sandbox root binary config tools name original
    new_sandbox; sandbox="$NEW_SANDBOX"; root="$sandbox/root"
    binary="$sandbox/server"; config="$sandbox/config.json"; tools="$sandbox/no-python"
    mkdir -p "$root" "$tools"
    make_fake_binary "$binary" old; make_config "$config" SyntheticOwnerPassword42
    for name in awk bash base64 cat chmod chown cmp cp cut date dd df diff dirname du env find flock grep head id install jq kill ln ls mkdir mktemp mv od pgrep readlink rm rmdir sed sha256sum sleep sort stat sync tail tar timeout tr uname wc xargs; do
        original="$(type -P "$name" || true)"
        [[ -z "$original" ]] || ln -s "$original" "$tools/$name"
    done
    [[ ! -e "$tools/python3" && ! -e "$tools/go" ]] || fail "неверное окружение без Python"
    PATH="$tools" run_installer "$root" install --binary "$binary" --config "$config" --yes >"$sandbox/output" 2>&1 || { cat "$sandbox/output"; fail "установка требует Python"; }
    cp -a "$root/etc/wdtt" "$sandbox/before"
    make_fake_binary "$binary" updated
    PATH="$tools" run_installer "$root" install --binary "$binary" --yes >"$sandbox/output" 2>&1 || { cat "$sandbox/output"; fail "обновление требует Python"; }
    [[ "$("$root/usr/local/bin/wdtt-server" --build-id)" == updated ]] || fail "новый сервер не установлен"
    diff -qr "$sandbox/before" "$root/etc/wdtt" >/dev/null || fail "обновление без Python изменило данные"
    make_fake_binary "$binary" failed
    if PATH="$tools" WDTT_INSTALLER_TEST_FAIL_AT=files_replaced run_installer "$root" install --binary "$binary" --yes >"$sandbox/output" 2>&1; then fail "ошибка не остановила обновление"; fi
    [[ "$("$root/usr/local/bin/wdtt-server" --build-id)" == updated ]] || { cat "$sandbox/output"; fail "откат требует Python"; }
    diff -qr "$sandbox/before" "$root/etc/wdtt" >/dev/null || fail "откат без Python изменил данные"
    [[ -f "$root/var/lib/wdtt-server-installer/.test-service-active" ]] || fail "служба не восстановлена"
    pass "установка, обновление и полный откат работают без Python и Go на сервере"
}

printf '1..82\n'
test_install_update_and_restore_do_not_need_python
test_detached_update_survives_terminal_loss
test_killed_update_recovers_full_backup_at_boot
test_legacy_unmarked_data_only_is_adopted_without_loss
test_shared_app_lock_blocks_manual_adoption
test_pending_app_transaction_blocks_manual_adoption
test_newer_installed_server_cannot_be_downgraded
test_help_and_syntax
test_large_disk_value_is_checked_without_awk_overflow
test_menu_stays_open_after_failed_doctor
test_menu_firewall_settings_are_russian
test_menu_russian_back_key_works
test_single_latin_y_is_not_yes_confirmation
test_deploy_compatibility_contract
test_wizard_on_android_deploy_is_guidance_not_failure
test_rejects_open_config_permissions
test_dry_run_does_not_write
test_first_install_keeps_secrets_out_of_unit
test_owned_update_preserves_database
test_refuses_foreign_install
test_android_deploy_requires_explicit_adoption
test_preserved_android_data_requires_explicit_adoption
test_failed_preserved_android_adoption_restores_data_only_state
test_preserved_android_data_rejects_forged_or_unsafe_marker
test_interrupted_preserved_android_adoption_recovers_before_retry
test_android_backup_history_survives_adoption
test_android_adoption_requires_current_contract_marker
test_failed_android_adoption_restores_legacy_owner
test_handoff_android_preserves_data_and_allows_roundtrip
test_handoff_android_rejects_non_owned_install
test_failed_handoff_android_rolls_back_owner_and_data
test_handoff_android_preserves_owned_firewall_rule
test_failed_handoff_preserves_owned_firewall_rule
test_handoff_preserves_disabled_and_stopped_service
test_interrupted_committed_handoff_finishes_safely
test_regular_install_finishes_committed_handoff_recovery
test_failed_health_check_rolls_back_first_install
test_rejects_malformed_config
test_failed_update_restores_previous_binary
test_real_server_binary_passes_preflight
test_rejects_symlinked_test_root
test_init_config_creates_protected_file
test_bot_settings_install_update_preserve_and_rollback
test_init_config_with_bot_and_bot_config_validation
test_interactive_initial_bot_prompt_hides_token
test_init_config_never_overwrites
test_monitor_reports_safe_aggregates
test_update_preserves_custom_runtime_defaults
test_failed_update_restores_entire_config_tree
test_interrupted_update_recovers_before_retry
test_parallel_installer_is_rejected
test_route_collision_is_rejected
test_symlink_inside_config_is_rejected
test_doctor_reports_healthy_install
test_firewall_opt_in_adds_only_dtls_rule
test_firewall_default_does_not_change_rules
test_firewall_rule_rolls_back_on_failure
test_partial_first_replacement_rolls_back
test_owned_update_applies_selected_settings_atomically
test_existing_firewall_rule_survives_rollback
test_identical_repeat_is_noop
test_enabled_but_stopped_service_is_repaired
test_disabled_and_stopped_service_remains_noop
test_installer_version_difference_triggers_update
test_rejects_incompatible_server_version
test_network_preflight_requires_nat_and_default_route
test_nested_database_corruption_blocks_update
test_missing_wg_keys_blocks_update
test_port_change_requires_explicit_migration
test_port_migration_updates_owner_and_clients
test_network_health_failure_rolls_back
test_tampered_backup_manifest_blocks_recovery
test_database_larger_than_old_limit_is_accepted
test_owned_firewall_rule_moves_with_port
test_managed_file_permissions_are_checked
test_firewall_port_migration_rollback_restores_old_rule
test_interrupted_restore_can_resume
test_state_directory_permissions_are_checked
