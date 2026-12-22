#!/bin/bash
# ==============================================================================
#  TARVIS Server — Универсальный установщик для VPS
#  Поддержка: Debian 11+, Ubuntu 20.04+, CentOS/RHEL/Fedora/AlmaLinux/Rocky
#  Версия: 3.20  |  Дата: 2026-12-20
#  NAT:  MASQUERADE через iptables
#  WG:   порт 56001 (не конфликтует с существующим WG на 51820)
#  DTLS: порт 56000
# ==============================================================================
set -euo pipefail

readonly SCRIPT_VERSION="3.20"
readonly WDTT_DEPLOY_CONTRACT_VERSION="1"
readonly WDTT_SERVER_VERSION="23"
readonly WDTT_SERVER_BINARY_PATH="/usr/local/bin/wdtt-server"
readonly WDTT_SYSTEMD_UNIT_PATH="/etc/systemd/system/wdtt.service"
readonly WDTT_ANDROID_DEPLOY_MARKER="Managed by WDTT Plus Android deploy"
readonly WDTT_ANDROID_PRESERVED_MARKER="Preserved by WDTT Plus Android deploy"
readonly WDTT_ANDROID_CONTRACT_MARKER="WDTT deploy compatibility: 1"
readonly WDTT_STANDALONE_MARKER="Managed by WDTT Plus standalone server installer"
readonly WDTT_STANDALONE_OWNERSHIP_PATH="/var/lib/wdtt-server-installer/ownership"
readonly WDTT_STANDALONE_TRANSACTION_PATH="/var/lib/wdtt-server-installer/transaction"
readonly LOG_FILE="/var/log/wdtt-install.log"
readonly WG_PORT="${WDTT_WG_PORT:-56001}"
readonly DTLS_PORT="${WDTT_DTLS_PORT:-56000}"
readonly SSH_PORT="${WDTT_SSH_PORT:-22}"
readonly MAX_PASSWORDS="${WDTT_MAX_PASSWORDS:-50}"
readonly MAX_WORKERS_PER_ACCESS="${WDTT_MAX_WORKERS_PER_ACCESS:-0}"
readonly MAX_HANDSHAKES="${WDTT_MAX_HANDSHAKES:-32}"
readonly HANDSHAKE_RATE="${WDTT_HANDSHAKE_RATE:-24}"
readonly MAX_CLIENT_MBPS="${WDTT_MAX_CLIENT_MBPS:-0}"
readonly WG_BACKEND="${WDTT_WG_BACKEND:-auto}"
readonly WDTT_DNS="${WDTT_DNS:-}"
readonly WDTT_PRESERVE_DATA="${WDTT_PRESERVE_DATA:-0}"
readonly WDTT_INSTALL_MODE="${WDTT_INSTALL_MODE:-}"
readonly WDTT_IFACE="wdtt0"
readonly WDTT_CONFIG_DIR="/etc/wdtt"
readonly WDTT_ACCESS_DB="passwords.json"
readonly WDTT_ACCESS_DB_PREVIOUS="passwords.json.previous"
readonly WDTT_WG_KEYS="wg-keys.dat"
readonly WDTT_STAGED_DB="${WDTT_STAGED_DB:-}"
readonly WDTT_STAGED_SERVER="${WDTT_STAGED_SERVER:-/tmp/wdtt-server}"
readonly IPT_COMMENT="WDTT_MANAGED"
# New copies have explicit ownership. The old WDTT_MIRRORED comment is
# ambiguous and must never be adopted or deleted merely by its port number.
readonly IPT_MIRROR_COMMENT="WDTT_MIRRORED_OWNED"

validate_port() {
    local name="$1" value="$2"
    case "$value" in
        ''|*[!0-9]*) die "$name должен быть числом от 1 до 65535, получено: $value" ;;
    esac
    if [ "$value" -lt 1 ] || [ "$value" -gt 65535 ]; then
        die "$name должен быть в диапазоне 1..65535, получено: $value"
    fi
}

validate_runtime_limits() {
    if [ -n "$WDTT_DNS" ]; then
        [ "${#WDTT_DNS}" -le 255 ] || die "WDTT_DNS слишком длинный"
        case "$WDTT_DNS" in
            *[!0-9a-fA-F:.,]*|,*|*,|*,,*) die "WDTT_DNS должен содержать только адреса DNS" ;;
        esac
        local dns_rest="$WDTT_DNS" dns_count=1
        while [ "$dns_rest" != "${dns_rest#*,}" ]; do
            dns_count=$((dns_count + 1))
            dns_rest="${dns_rest#*,}"
        done
        [ "$dns_count" -le 4 ] || die "WDTT_DNS содержит слишком много адресов"
    fi
    for item in \
        "WDTT_MAX_PASSWORDS:$MAX_PASSWORDS" \
        "WDTT_MAX_HANDSHAKES:$MAX_HANDSHAKES"; do
        local name="${item%%:*}" value="${item#*:}"
        case "$value" in
            ''|*[!0-9]*) die "$name должен быть положительным целым числом" ;;
        esac
        [ "$value" -ge 1 ] || die "$name должен быть не меньше 1"
    done
    case "$MAX_WORKERS_PER_ACCESS" in
        ''|*[!0-9]*) die "WDTT_MAX_WORKERS_PER_ACCESS должен быть целым числом" ;;
    esac
    for item in \
        "WDTT_HANDSHAKE_RATE:$HANDSHAKE_RATE" \
        "WDTT_MAX_CLIENT_MBPS:$MAX_CLIENT_MBPS"; do
        local name="${item%%:*}" value="${item#*:}"
        case "$value" in
            ''|*[!0-9.]*) die "$name должен быть неотрицательным числом" ;;
        esac
    done
    case "$WG_BACKEND" in
        auto|kernel|userspace) ;;
        *) die "WDTT_WG_BACKEND должен быть auto, kernel или userspace" ;;
    esac
}

# ─── Цвета ───────────────────────────────────────────────────────────────────
C_GREEN=''; C_YELLOW=''; C_RED=''
C_CYAN='';  C_BOLD='';      C_NC=''

log_info()  { echo -e "${C_GREEN}[✓]${C_NC} $*" | tee -a "$LOG_FILE"; }
log_warn()  { echo -e "${C_YELLOW}[!]${C_NC} $*" | tee -a "$LOG_FILE"; }
log_error() { echo -e "${C_RED}[✗]${C_NC} $*" | tee -a "$LOG_FILE"; }
log_step()  { echo -e "${C_CYAN}[►]${C_NC} ${C_BOLD}$*${C_NC}" | tee -a "$LOG_FILE"; }

die() { log_error "$*"; exit 1; }

prog() { echo "WDTT_PROGRESS|$1|$2"; }

# ─── Проверка root ────────────────────────────────────────────────────────────
check_root() {
    if [ "$(id -u)" -ne 0 ]; then
        die "Скрипт должен быть запущен от root. Если sudo отсутствует, зайдите под root и запустите: bash $0 $*"
    fi
}

# ─── Определение ОС ──────────────────────────────────────────────────────────
OS_ID="" ; PKG_MGR=""

detect_os() {
    log_step "Определение операционной системы..."
    if [ ! -f /etc/os-release ]; then
        die "Файл /etc/os-release не найден."
    fi
    . /etc/os-release
    OS_ID="${ID:-unknown}"
    case "$OS_ID" in
        ubuntu|debian|linuxmint|pop)     PKG_MGR="apt" ;;
        centos|rhel|rocky|almalinux|oracle) PKG_MGR="yum"
            command -v dnf &>/dev/null && PKG_MGR="dnf" ;;
        fedora)                          PKG_MGR="dnf" ;;
        arch|manjaro|endeavouros)        PKG_MGR="pacman" ;;
        *) die "Неподдерживаемый дистрибутив: $OS_ID" ;;
    esac
    log_info "ОС: ${PRETTY_NAME:-$OS_ID} | PM: $PKG_MGR"
}

# ─── Пакеты ──────────────────────────────────────────────────────────────────
pkg_update_done=0

pkg_update() {
    [ "$pkg_update_done" = "1" ] && return 0
    log_step "Обновление индексов пакетов..."
    case "$PKG_MGR" in
        apt)
            export DEBIAN_FRONTEND=noninteractive
            apt-get update -y >>"$LOG_FILE" 2>&1 || log_warn "apt update завершился с ошибкой, пробую продолжить"
            ;;
        dnf)    dnf makecache -y >>"$LOG_FILE" 2>&1 || true ;;
        yum)    yum makecache -y >>"$LOG_FILE" 2>&1 || true ;;
        pacman) pacman -Sy --noconfirm >>"$LOG_FILE" 2>&1 || true ;;
    esac
    pkg_update_done=1
}

pkg_install() {
    [ "$#" -eq 0 ] && return 0
    case "$PKG_MGR" in
        apt)
            export DEBIAN_FRONTEND=noninteractive
            apt-get install -y -qq "$@" >>"$LOG_FILE" 2>&1
            ;;
        dnf)    dnf install -y "$@" >>"$LOG_FILE" 2>&1 ;;
        yum)    yum install -y "$@" >>"$LOG_FILE" 2>&1 ;;
        pacman) pacman -S --noconfirm --needed "$@" >>"$LOG_FILE" 2>&1 ;;
    esac
}

install_prerequisites() {
    prog 0.08 "Пакеты..."
    if command -v ip >/dev/null && command -v systemctl >/dev/null &&
       { command -v iptables >/dev/null || command -v nft >/dev/null; }; then
        log_info "Системные утилиты доступны; установка и обновление пакетов не нужны"
        return 0
    fi
    pkg_update
    log_step "Установка базовых зависимостей..."

    case "$PKG_MGR" in
        apt)
            pkg_install ca-certificates iproute2 iptables nftables procps psmisc || \
                log_warn "Часть apt-пакетов не установилась, продолжаю с доступными утилитами"
            pkg_install wireguard-tools || \
                log_warn "wireguard-tools не установлен; будет использован userspace WireGuard"
            ;;
        dnf|yum)
            pkg_install ca-certificates iproute iptables nftables procps-ng psmisc || \
                log_warn "Часть rpm-пакетов не установилась, продолжаю с доступными утилитами"
            pkg_install wireguard-tools || \
                log_warn "wireguard-tools не установлен; будет использован userspace WireGuard"
            ;;
        pacman)
            pkg_install ca-certificates iproute2 iptables nftables procps-ng psmisc || \
                log_warn "Часть pacman-пакетов не установилась, продолжаю с доступными утилитами"
            pkg_install wireguard-tools || \
                log_warn "wireguard-tools не установлен; будет использован userspace WireGuard"
            ;;
    esac
}

require_runtime_tools() {
    command -v sync >/dev/null 2>&1 || die "Команда sync не найдена. Нужен пакет coreutils."
    command -v ip >/dev/null 2>&1 || die "Команда ip не найдена. Установите iproute2/iproute."
    command -v systemctl >/dev/null 2>&1 || die "systemctl не найден. Нужен VPS с systemd."
}

# ─── Автоопределение WAN-интерфейса ──────────────────────────────────────────
detect_wan_interface() {
    local routes iface="" addresses candidate ignored
    routes=$(ip -4 route show default) || return 1
    iface=$(printf '%s\n' "$routes" | awk '$1=="default" {for(i=1;i<NF;i++) if($i=="dev") {print $(i+1); exit}}')
    if [ -n "$iface" ]; then
        [ "$iface" != lo ] && [ "$iface" != "$WDTT_IFACE" ] || return 1
        ip link show dev "$iface" >/dev/null 2>&1 || return 1
        printf '%s\n' "$iface"
        return 0
    fi
    # A nonempty unusable/blocked route must not turn into a guessed interface.
    [ -z "$routes" ] || return 1
    addresses=$(ip -4 -o addr show up scope global) || return 1
    while read -r ignored candidate ignored; do
        [ -n "$candidate" ] || continue
        # Prefer a real name containing @ when it exists. Otherwise remove
        # only the display metadata and verify the resulting kernel name.
        if ! ip link show dev "$candidate" >/dev/null 2>&1; then
            candidate=${candidate%%@*}
            ip link show dev "$candidate" >/dev/null 2>&1 || continue
        fi
        case "$candidate" in lo|"$WDTT_IFACE") continue ;; esac
        [ -z "$iface" ] || [ "$iface" = "$candidate" ] || return 1
        iface=$candidate
    done <<< "$addresses"
    [ -n "$iface" ] || return 1
    printf '%s\n' "$iface"
}

# ─── Firewall helpers ────────────────────────────────────────────────────────
FW_BACKEND=""

iptables_add_input() {
    local proto="$1" port="$2" comment="$3"
    [ "$FW_BACKEND" = "iptables" ] || return 0
    case "$proto:$port" in
        tcp:[0-9]*|udp:[0-9]*) ;;
        *) return 0 ;;
    esac
    [ "$port" -ge 1 ] 2>/dev/null && [ "$port" -le 65535 ] 2>/dev/null || return 0
    iptables -w 5 -C INPUT -p "$proto" --dport "$port" -m comment --comment "$comment" -j ACCEPT 2>/dev/null || \
        iptables -w 5 -I INPUT -p "$proto" --dport "$port" -m comment --comment "$comment" -j ACCEPT || return 1
    iptables -w 5 -C INPUT -p "$proto" --dport "$port" -m comment --comment "$comment" -j ACCEPT
}

mirror_port_to_iptables() {
    local proto="$1" port="$2" source="$3"
    # A repeat must neither duplicate an existing copy nor manufacture a
    # new copy from an older WDTT-owned permit in the nft compatibility view.
    case "$proto:$port" in tcp:[0-9]*|udp:[0-9]*) ;; *) return 0;; esac
    [ "$port" -ge 1 ] && [ "$port" -le 65535 ] || return 0
    if iptables -w 5 -C INPUT -p "$proto" --dport "$port" -m comment --comment "$IPT_MIRROR_COMMENT" -j ACCEPT 2>/dev/null; then
        return 0
    fi
    iptables_add_input "$proto" "$port" "$IPT_MIRROR_COMMENT" || return 1
    log_info "iptables: сохранён доступ $port/$proto из $source"
}

mirror_existing_firewall_ports_to_iptables() {
    # Port-only copies discard source restrictions and can expose SSH/services.
    # Historical rules are retained, never mirrored into a second firewall.
    return 0
}

detect_firewall() {
    if ! command -v iptables &>/dev/null && ! command -v nft &>/dev/null; then
        log_warn "iptables/nft не найдены. Пытаюсь установить firewall-пакеты..."
        pkg_update
        pkg_install iptables nftables || true
    fi
    if command -v iptables &>/dev/null; then
        FW_BACKEND="iptables"
        log_info "Firewall backend: iptables (принудительно)"
        # Existing permits can be source/interface limited. Never mirror them
        # as unrestricted accepts or alter SSH policy during a WDTT install.
    elif command -v nft &>/dev/null; then
        FW_BACKEND="nft"
        log_info "Firewall backend: nftables"
    else
        die "Не найдены iptables/nft: автоматическая настройка NAT невозможна."
    fi
}

assert_no_network_collision() {
    command -v ss >/dev/null || die "Для проверки занятых портов требуется ss (iproute2)."
    if ip link show wdtt0 >/dev/null 2>&1; then
        die "Интерфейс wdtt0 уже используется. Чужой интерфейс не удаляется."
    fi
    [ -z "$(ss -H -lun "sport = :$DTLS_PORT")" ] && [ -z "$(ss -H -lun "sport = :$WG_PORT")" ] ||
        die "Выбранный UDP-порт занят другой службой. Измените порты TARVIS и повторите установку."
    ip -4 route show table all | awk '
      function address(s,a,n){n=split(s,a,".");if(n!=4)return -1;return ((a[1]*256+a[2])*256+a[3])*256+a[4]}
      BEGIN{target=((10*256+66)*256+66)*256;conflict=0}
      {n=split($1,p,"/");bits=(n==2?p[2]:32);ip=address(p[1]);if(ip>=0&&bits>0&&bits<=32){size=2^(32-bits);first=int(ip/size)*size;if(first<=target+255&&first+size-1>=target)conflict=1}}
      END{exit conflict}' || die "Подсеть 10.66.66.0/24 пересекается с существующим маршрутом. Сеть сервера не изменялась."
}

# ─── Firewall-абстракция ─────────────────────────────────────────────────────
ensure_nft_wdtt() {
    nft list table inet wdtt >/dev/null 2>&1 || nft add table inet wdtt || return 1
    nft list chain inet wdtt input >/dev/null 2>&1 ||
        nft add chain inet wdtt input '{ type filter hook input priority 0; policy accept; }' || return 1
    nft list chain inet wdtt forward >/dev/null 2>&1 ||
        nft add chain inet wdtt forward '{ type filter hook forward priority 0; policy accept; }'
}

fw_add_input_udp() {
    local port="$1"
    case "$FW_BACKEND" in
        iptables)
            iptables_add_input udp "$port" "$IPT_COMMENT"
            ;;
        nft)
            ensure_nft_wdtt || return 1
            nft add rule inet wdtt input udp dport "$port" accept
            ;;
        none) ;;
    esac
}

fw_add_input_tcp() {
    local port="$1"
    case "$FW_BACKEND" in
        iptables)
            iptables_add_input tcp "$port" "$IPT_COMMENT"
            ;;
        nft)
            ensure_nft_wdtt || return 1
            nft add rule inet wdtt input tcp dport "$port" accept
            ;;
        none) ;;
    esac
}

fw_add_input_udp_range() {
    local from="$1" to="$2"
    case "$FW_BACKEND" in
        iptables|nft) log_warn "Пропускаю широкий UDP range $from-$to: это не изолировано и может влиять на чужие сервисы." ;;
        none) ;;
    esac
}

fw_add_forward() {
    case "$FW_BACKEND" in
        iptables)
            iptables -w 5 -C FORWARD -i "$WDTT_IFACE" -m comment --comment "$IPT_COMMENT" -j ACCEPT 2>/dev/null || \
                iptables -w 5 -I FORWARD -i "$WDTT_IFACE" -m comment --comment "$IPT_COMMENT" -j ACCEPT || return 1
            iptables -w 5 -C FORWARD -o "$WDTT_IFACE" -m comment --comment "$IPT_COMMENT" -j ACCEPT 2>/dev/null || \
                iptables -w 5 -I FORWARD -o "$WDTT_IFACE" -m comment --comment "$IPT_COMMENT" -j ACCEPT || return 1
            iptables -w 5 -C FORWARD -i "$WDTT_IFACE" -m comment --comment "$IPT_COMMENT" -j ACCEPT &&
                iptables -w 5 -C FORWARD -o "$WDTT_IFACE" -m comment --comment "$IPT_COMMENT" -j ACCEPT
            ;;
        nft)
            ensure_nft_wdtt || return 1
            nft insert rule inet wdtt forward iifname "\"$WDTT_IFACE\"" accept || return 1
            nft insert rule inet wdtt forward oifname "\"$WDTT_IFACE\"" accept
            ;;
        *) return 1 ;;
    esac
}

fw_add_masquerade() {
    local iface="$1" subnet="$2"
    case "$FW_BACKEND" in
        iptables)
            iptables -w 5 -t nat -C POSTROUTING -s "$subnet" -o "$iface" -m comment --comment "$IPT_COMMENT" -j MASQUERADE 2>/dev/null || \
                iptables -w 5 -t nat -I POSTROUTING 1 -s "$subnet" -o "$iface" -m comment --comment "$IPT_COMMENT" -j MASQUERADE || return 1
            iptables -w 5 -t nat -C POSTROUTING -s "$subnet" -o "$iface" -m comment --comment "$IPT_COMMENT" -j MASQUERADE
            ;;
        nft)
            nft list table ip wdtt >/dev/null 2>&1 || nft add table ip wdtt || return 1
            nft list chain ip wdtt postrouting >/dev/null 2>&1 ||
                nft add chain ip wdtt postrouting '{ type nat hook postrouting priority 100; }' || return 1
            local quoted_iface=${iface//\\/\\\\}
            quoted_iface=${quoted_iface//\"/\\\"}
            nft insert rule ip wdtt postrouting ip saddr "$subnet" oifname "\"$quoted_iface\"" masquerade
            ;;
        *) return 1 ;;
    esac
}

fw_add_mss_clamping() {
    local subnet="$1"
    case "$FW_BACKEND" in
        iptables)
            # Применяем правило ТОЛЬКО к нашей подсети TARVIS
            iptables -t mangle -C FORWARD -s "$subnet" -p tcp -m tcp --tcp-flags SYN,RST SYN -m comment --comment "$IPT_COMMENT" -j TCPMSS --clamp-mss-to-pmtu 2>/dev/null || \
                iptables -t mangle -I FORWARD -s "$subnet" -p tcp -m tcp --tcp-flags SYN,RST SYN -m comment --comment "$IPT_COMMENT" -j TCPMSS --clamp-mss-to-pmtu 2>/dev/null || true
            iptables -t mangle -C FORWARD -d "$subnet" -p tcp -m tcp --tcp-flags SYN,RST SYN -m comment --comment "$IPT_COMMENT" -j TCPMSS --clamp-mss-to-pmtu 2>/dev/null || \
                iptables -t mangle -I FORWARD -d "$subnet" -p tcp -m tcp --tcp-flags SYN,RST SYN -m comment --comment "$IPT_COMMENT" -j TCPMSS --clamp-mss-to-pmtu 2>/dev/null || true
            ;;
        nft)
            nft add table inet wdtt_mangle 2>/dev/null || true
            nft add chain inet wdtt_mangle forward '{ type filter hook forward priority -150; policy accept; }' 2>/dev/null || true
            nft add rule inet wdtt_mangle forward ip saddr "$subnet" tcp flags syn tcp option maxseg size set rt mtu 2>/dev/null || true
            nft add rule inet wdtt_mangle forward ip daddr "$subnet" tcp flags syn tcp option maxseg size set rt mtu 2>/dev/null || true
            ;;
        none) ;;
    esac
}

fw_add_established() {
    return 0
}

fw_cleanup_wdtt_rules() {
    local iface="$1"
    if command -v iptables >/dev/null 2>&1; then
        for i in {1..5}; do
            local nat_iface
            for nat_iface in "$iface" $(ls /sys/class/net 2>/dev/null || true); do
                [ -n "$nat_iface" ] && iptables -t nat -D POSTROUTING -s 10.66.66.0/24 -o "$nat_iface" -m comment --comment "$IPT_COMMENT" -j MASQUERADE 2>/dev/null || true
            done
            iptables -t mangle -D FORWARD -s 10.66.66.0/24 -p tcp -m tcp --tcp-flags SYN,RST SYN -m comment --comment "$IPT_COMMENT" -j TCPMSS --clamp-mss-to-pmtu 2>/dev/null || true
            iptables -t mangle -D FORWARD -d 10.66.66.0/24 -p tcp -m tcp --tcp-flags SYN,RST SYN -m comment --comment "$IPT_COMMENT" -j TCPMSS --clamp-mss-to-pmtu 2>/dev/null || true
            iptables -D INPUT -p udp --dport ${DTLS_PORT} -m comment --comment "$IPT_COMMENT" -j ACCEPT 2>/dev/null || true
            iptables -D INPUT -p udp --dport ${WG_PORT} -m comment --comment "$IPT_COMMENT" -j ACCEPT 2>/dev/null || true
            iptables -D FORWARD -i "$WDTT_IFACE" -m comment --comment "$IPT_COMMENT" -j ACCEPT 2>/dev/null || true
            iptables -D FORWARD -o "$WDTT_IFACE" -m comment --comment "$IPT_COMMENT" -j ACCEPT 2>/dev/null || true
        done
    fi
    # A WDTT-named nft table can contain administrator rules. Current runtime
    # cleanup uses the server's exact, journalled rules; never delete a table.
}

cleanup_wdtt_network() {
    [ -e "$WDTT_CONFIG_DIR/.network-state.json" ] || [ -L "$WDTT_CONFIG_DIR/.network-state.json" ] || return 0
    [ -f "$WDTT_SERVER_BINARY_PATH" ] && [ ! -L "$WDTT_SERVER_BINARY_PATH" ] && [ -x "$WDTT_SERVER_BINARY_PATH" ] || return 1
    "$WDTT_SERVER_BINARY_PATH" -config-dir "$WDTT_CONFIG_DIR" -network-cleanup
}

secure_preserved_config() {
    [ -d "$WDTT_CONFIG_DIR" ] || return 0
    [ ! -L "$WDTT_CONFIG_DIR" ] || die "$WDTT_CONFIG_DIR не должен быть символической ссылкой"
    local name path
    for name in "$WDTT_ACCESS_DB" "$WDTT_ACCESS_DB_PREVIOUS" "$WDTT_WG_KEYS" "outbound-profile.env"; do
        path="$WDTT_CONFIG_DIR/$name"
        [ -e "$path" ] || continue
        [ -f "$path" ] && [ ! -L "$path" ] || die "Небезопасный объект конфигурации: $path"
        chmod 600 "$path" || die "Не удалось защитить $path"
    done
}

# Keep this predicate aligned with Android's serverInstallationFileHelpers.
wdtt_config_directory_safe() {
    [ -d "$1" ] && [ ! -L "$1" ] || return 1
    [ "$(stat -c %u "$1")" = "$(id -u)" ] || return 1
    case "$(stat -c %a "$1")" in [0-7][0145][0145]) return 0;; *) return 1;; esac
}

wdtt_config_state_present() {
    local path="$1" entry
    [ -e "$path" ] || [ -L "$path" ] || return 1
    wdtt_config_directory_safe "$path" || return 0
    entry="$(find "$path" -mindepth 1 -maxdepth 1 ! -name outbound -print -quit)" || return 0
    [ -z "$entry" ] || return 0
    if [ -e "$path/outbound" ] || [ -L "$path/outbound" ]; then
        wdtt_config_directory_safe "$path/outbound" || return 0
        entry="$(find "$path/outbound" -mindepth 1 -maxdepth 1 -print -quit)" || return 0
        [ -z "$entry" ] || return 0
    fi
    return 1
}

validate_deploy_data_mode() {
    local database="$WDTT_CONFIG_DIR/$WDTT_ACCESS_DB"
    if [ -e "$WDTT_STANDALONE_OWNERSHIP_PATH" ] || [ -L "$WDTT_STANDALONE_OWNERSHIP_PATH" ] ||
       [ -e "$WDTT_STANDALONE_TRANSACTION_PATH" ] || [ -L "$WDTT_STANDALONE_TRANSACTION_PATH" ] ||
       { [ -f "$WDTT_SYSTEMD_UNIT_PATH" ] && grep -Fqx "# ${WDTT_STANDALONE_MARKER}" "$WDTT_SYSTEMD_UNIT_PATH"; }; then
        die "Операция остановлена: сервер управляется ручным установщиком или его транзакция не завершена. Сначала завершите восстановление и передачу управления."
    fi
    case "$WDTT_INSTALL_MODE" in
        fresh)
            [ "$WDTT_PRESERVE_DATA" = "0" ] ||
                die "Первичная установка несовместима с режимом сохранения"
            if [ -e "$WDTT_SYSTEMD_UNIT_PATH" ] || [ -L "$WDTT_SYSTEMD_UNIT_PATH" ] ||
               [ -e "$WDTT_SERVER_BINARY_PATH" ] || [ -L "$WDTT_SERVER_BINARY_PATH" ] ||
               wdtt_config_state_present "$WDTT_CONFIG_DIR"; then
                die "Первичная установка остановлена: после проверки появились следы TARVIS"
            fi
            ;;
        preserve)
            [ "$WDTT_PRESERVE_DATA" = "1" ] ||
                die "Обновление с сохранением запущено без защиты данных"
            if [ -f "$WDTT_STANDALONE_OWNERSHIP_PATH" ] &&
               grep -Fqx "${WDTT_STANDALONE_MARKER}" "$WDTT_STANDALONE_OWNERSHIP_PATH"; then
                die "Обновление остановлено: сервер управляется standalone-инсталлером"
            fi
            [ -d "$WDTT_CONFIG_DIR" ] && [ ! -L "$WDTT_CONFIG_DIR" ] ||
                die "Обновление остановлено: каталог данных Android-установки изменился после проверки"
            local preserved_extra
            preserved_extra=$(find "$WDTT_CONFIG_DIR" -mindepth 1 -maxdepth 1 ! -name "$WDTT_ACCESS_DB" ! -name "$WDTT_WG_KEYS" -print -quit)
            if { [ -f "$WDTT_CONFIG_DIR/.android-deploy-preserved" ] &&
                 [ ! -L "$WDTT_CONFIG_DIR/.android-deploy-preserved" ] &&
                 grep -Fqx "$WDTT_ANDROID_PRESERVED_MARKER" "$WDTT_CONFIG_DIR/.android-deploy-preserved"; } ||
               { [ ! -e "$WDTT_SYSTEMD_UNIT_PATH" ] && [ ! -L "$WDTT_SYSTEMD_UNIT_PATH" ] &&
                 [ ! -e "$WDTT_SERVER_BINARY_PATH" ] && [ ! -L "$WDTT_SERVER_BINARY_PATH" ] &&
                 [ -z "$preserved_extra" ] && [ "$(stat -c %a "$WDTT_CONFIG_DIR")" = 700 ] &&
                 [ "$(stat -c %a "$database")" = 600 ] && [ "$(stat -c %a "$WDTT_CONFIG_DIR/$WDTT_WG_KEYS")" = 600 ]; }; then
                [ ! -e "$WDTT_SYSTEMD_UNIT_PATH" ] && [ ! -e "$WDTT_SERVER_BINARY_PATH" ] &&
                  [ -f "$WDTT_CONFIG_DIR/$WDTT_ACCESS_DB" ] && [ ! -L "$WDTT_CONFIG_DIR/$WDTT_ACCESS_DB" ] &&
                  [ -f "$WDTT_CONFIG_DIR/$WDTT_WG_KEYS" ] && [ ! -L "$WDTT_CONFIG_DIR/$WDTT_WG_KEYS" ] ||
                    die "Обновление остановлено: сохранённые данные Android-деплоя изменились после проверки"
            else
              [ -f "$WDTT_SYSTEMD_UNIT_PATH" ] && [ ! -L "$WDTT_SYSTEMD_UNIT_PATH" ] &&
                [ -x "$WDTT_SERVER_BINARY_PATH" ] && [ ! -L "$WDTT_SERVER_BINARY_PATH" ] ||
                  die "Обновление остановлено: признаки Android-установки изменились после проверки"
              if grep -Fqx "# ${WDTT_ANDROID_DEPLOY_MARKER}" "$WDTT_SYSTEMD_UNIT_PATH"; then
                grep -Fqx "# ${WDTT_ANDROID_CONTRACT_MARKER}" "$WDTT_SYSTEMD_UNIT_PATH" ||
                    die "Обновление остановлено: версия контракта установки не поддерживается"
              else
                [ -f "$WDTT_CONFIG_DIR/$WDTT_WG_KEYS" ] &&
                  [ ! -L "$WDTT_CONFIG_DIR/$WDTT_WG_KEYS" ] &&
                  grep -Eq '^ExecStart=/usr/local/bin/wdtt-server([[:space:]]|$)' "$WDTT_SYSTEMD_UNIT_PATH" &&
                  grep -Eq '(^|[[:space:]])-config-dir[[:space:]]+/etc/wdtt([[:space:]]|$)' "$WDTT_SYSTEMD_UNIT_PATH" &&
                  grep -Fq 'wdtt0' "$WDTT_SYSTEMD_UNIT_PATH" ||
                    die "Обновление остановлено: не удалось подтвердить старую Android-установку"
              fi
            fi
            ;;
        reset)
            [ "$WDTT_PRESERVE_DATA" = "0" ] ||
                die "Полный сброс несовместим с режимом сохранения"
            ;;
        *)
            die "Приложение не указало безопасный режим установки"
            ;;
    esac
    if [ -e "$database" ] && [ "$WDTT_PRESERVE_DATA" != "1" ]; then
        die "Найдена существующая база TARVIS. Обновление разрешено только в режиме сохранения; явный сброс должен заранее удалить старую базу после подтверждения в приложении."
    fi
    if [ "$WDTT_PRESERVE_DATA" = "1" ]; then
        [ -f "$database" ] && [ ! -L "$database" ] && [ -s "$database" ] ||
            die "Режим сохранения требует обычный непустой passwords.json"
        secure_preserved_config
    fi
    if [ -n "$WDTT_STAGED_DB" ]; then
        [ -f "$WDTT_STAGED_DB" ] && [ ! -L "$WDTT_STAGED_DB" ] && [ -s "$WDTT_STAGED_DB" ] ||
            die "Подготовленная база TARVIS отсутствует или небезопасна"
        [ "$(stat -c '%a' "$WDTT_STAGED_DB")" = "600" ] ||
            die "Подготовленная база TARVIS должна иметь права 600"
    fi
}

# ══════════════════════════════════════════════════════════════════════════════
#  WDTT PLUS SERVER DEPLOYMENT
# ══════════════════════════════════════════════════════════════════════════════

# ─── Очистка старого TARVIS ─────────────────────────────────────────────────────
wdtt_cleanup() {
    prog 0.05 "Очистка..."
    echo "🧹 Очистка старой установки TARVIS..."

    systemctl unmask wdtt 2>/dev/null || true
    systemctl stop wdtt 2>/dev/null || true
    cleanup_wdtt_network || die "Не удалось безопасно восстановить сеть TARVIS; данные и журнал сохранены."
    if ip link show "$WDTT_IFACE" >/dev/null 2>&1; then
        die "Интерфейс wdtt0 уже существует без подтверждённого владения. Чужой интерфейс не удаляется."
    fi

    if [ "$WDTT_PRESERVE_DATA" = "1" ]; then
        secure_preserved_config
        echo "✓ Режим обновления: всё содержимое /etc/wdtt сохранено"
    else
        systemctl disable wdtt 2>/dev/null || true
        rm -f /etc/systemd/system/wdtt.service 2>/dev/null || true
        systemctl daemon-reload 2>/dev/null || true
        rm -f /usr/local/bin/wdtt-server 2>/dev/null || true
    fi

    echo "✓ Очистка завершена (база доступа сохранена)"
}

# ─── Sysctl тюнинг ───────────────────────────────────────────────────────────
setup_sysctl() {
    prog 0.20 "Проверка сети..."
    echo "✓ Общие настройки TCP/UDP сохраняются; необходимой пересылкой IPv4 управляет журнал сервера."
}

# ─── Настройка NAT + Firewall ─────────────────────────────────────────────────
setup_nat_and_firewall() {
    prog 0.40 "NAT + Firewall..."
    echo "🛡  Настройка NAT и фаервола..."

    local iface
    iface=$(detect_wan_interface) || die "Не удалось однозначно определить готовый WAN-интерфейс IPv4."

    log_info "WAN-интерфейс: $iface"

    # === TARVIS порты ===
    # App-owned units opt into exactly these UDP permits with -manage-input.
    # INPUT/NAT/FORWARD are created by wdtt-server after its durable checkpoint.
    # Duplicating them here would make a failed first install unrollable.

    if [ "$FW_BACKEND" = "none" ]; then
        echo "⚠ NAT не настроен автоматически: firewall-бэкенд отсутствует"
    else
        echo "Сервер настроит MASQUERADE на $iface для 10.66.66.0/24 после сохранения сетевого журнала"
    fi
    echo "UDP-порты TARVIS: ${DTLS_PORT} (DTLS), ${WG_PORT} (WireGuard)"
    echo "Настройка TCP MSS Clamping будет проверена сервером при запуске"
}

# ─── Установка бинарника wdtt-server ──────────────────────────────────────────
setup_wdtt_binary() {
    prog 0.60 "Бинарник..."
    echo "📦 Установка wdtt-server..."

    if [ -f "$WDTT_STAGED_SERVER" ]; then
        [ ! -L "$WDTT_STAGED_SERVER" ] && [ -s "$WDTT_STAGED_SERVER" ] || die "Загруженный wdtt-server отсутствует или небезопасен"
        chmod +x "$WDTT_STAGED_SERVER"
        local staged_version
        staged_version="$("$WDTT_STAGED_SERVER" --version 2>/dev/null | head -n 1 || true)"
        [ "$staged_version" = "$WDTT_SERVER_VERSION" ] ||
            die "Загружен wdtt-server несовместимой версии: ожидается $WDTT_SERVER_VERSION, получено ${staged_version:-не определено}"
        rm -f /usr/local/bin/.wdtt-server.new
        install -m 0755 "$WDTT_STAGED_SERVER" /usr/local/bin/.wdtt-server.new || die "Не удалось подготовить новый wdtt-server"
        mv -f /usr/local/bin/.wdtt-server.new /usr/local/bin/wdtt-server || die "Не удалось атомарно заменить wdtt-server"
        rm -f -- "$WDTT_STAGED_SERVER"
        echo "✓ wdtt-server установлен"
    elif [ -f /usr/local/bin/wdtt-server ]; then
        echo "✓ wdtt-server уже установлен"
    else
        echo "⚠ wdtt-server не найден в /tmp/ — пропускаем"
        echo "  Загрузите бинарник вручную в /usr/local/bin/wdtt-server"
    fi

    if [ -x "$WDTT_SERVER_BINARY_PATH" ]; then
        local server_version
        server_version="$("$WDTT_SERVER_BINARY_PATH" --version 2>/dev/null | head -n 1 || true)"
        [ "$server_version" = "$WDTT_SERVER_VERSION" ] ||
            die "wdtt-server несовместимой версии: ожидается $WDTT_SERVER_VERSION, получено ${server_version:-не определено}"
    fi

    mkdir -p "$WDTT_CONFIG_DIR"
    chmod 700 "$WDTT_CONFIG_DIR"
    if [ -n "$WDTT_STAGED_DB" ]; then
        install -m 0600 "$WDTT_STAGED_DB" "$WDTT_CONFIG_DIR/.passwords.json.new" ||
            die "Не удалось подготовить passwords.json"
        mv -f "$WDTT_CONFIG_DIR/.passwords.json.new" "$WDTT_CONFIG_DIR/$WDTT_ACCESS_DB" ||
            die "Не удалось атомарно установить passwords.json"
        rm -f "$WDTT_STAGED_DB"
    fi
    secure_preserved_config
}

# ─── Systemd-сервис TARVIS ─────────────────────────────────────────────────────
setup_wdtt_service() {
    prog 0.75 "Сервис..."
    echo "🔧 Создание systemd-сервиса TARVIS..."

local unit_tmp="/etc/systemd/system/.wdtt.service.new"
local dns_arg=""
[ -z "$WDTT_DNS" ] || dns_arg=" -dns ${WDTT_DNS}"
rm -f "$unit_tmp"
cat > "$unit_tmp" << WDTTSVC
# ${WDTT_ANDROID_DEPLOY_MARKER}
# ${WDTT_ANDROID_CONTRACT_MARKER}
[Unit]
Description=TARVIS Server
After=network.target network-online.target
Wants=network-online.target

[Service]
Type=simple
ExecStart=${WDTT_SERVER_BINARY_PATH} -listen 0.0.0.0:${DTLS_PORT} -wg-port ${WG_PORT} -config-dir ${WDTT_CONFIG_DIR} -max-passwords ${MAX_PASSWORDS} -max-workers-per-access ${MAX_WORKERS_PER_ACCESS} -max-handshakes ${MAX_HANDSHAKES} -handshake-rate ${HANDSHAKE_RATE} -max-client-mbps ${MAX_CLIENT_MBPS} -wg-backend ${WG_BACKEND}${dns_arg} -manage-input
Restart=always
RestartSec=5
LimitNOFILE=65535

[Install]
WantedBy=multi-user.target
WDTTSVC

    chmod 644 "$unit_tmp"
    mv -f "$unit_tmp" "$WDTT_SYSTEMD_UNIT_PATH" || die "Не удалось атомарно установить wdtt.service"

    systemctl daemon-reload
    systemctl unmask wdtt >/dev/null 2>&1 || true
    systemctl enable wdtt >/dev/null 2>&1 || true
    echo "✓ Сервис wdtt.service создан и включён"
}

# Retire only exact historical hooks generated by this deploy script. Never
# remove an administrator's custom hook, open SSH, or regenerate other settings.
secure_wdtt_service() {
    local replacement
    replacement=$(mktemp "$(dirname "$WDTT_SYSTEMD_UNIT_PATH")/.wdtt-unit.XXXXXX")
    if ! {
    if [ -x "${WDTT_OPERATION_TOOL:-/var/lib/wdtt-server-installer/update-runtime/runtime}" ]; then
        "${WDTT_OPERATION_TOOL:-/var/lib/wdtt-server-installer/update-runtime/runtime}" util unit "$WDTT_SYSTEMD_UNIT_PATH" "$replacement" "${WDTT_SERVICE_BASELINE:-}" "${WDTT_EXPECTED_UNIT:-}" "${WDTT_APPLY_INSTALL_SETTINGS:-0}" "${WDTT_DTLS_PORT:-}" "${WDTT_WG_PORT:-}"
    else
    python3 - "$WDTT_SYSTEMD_UNIT_PATH" "$replacement" "${WDTT_SERVICE_BASELINE:-}" "${WDTT_EXPECTED_UNIT:-}" "${WDTT_APPLY_INSTALL_SETTINGS:-0}" "${WDTT_DTLS_PORT:-}" "${WDTT_WG_PORT:-}" <<'WDTT_SAFE_UNIT'
import os,re,stat,sys
source,target,baseline,expected,apply_settings,dtls_port,wg_port=sys.argv[1:]
info=os.lstat(source)
if not stat.S_ISREG(info.st_mode) or info.st_nlink!=1 or info.st_size>262144: raise ValueError('unsafe unit')
with open(source,'rb') as file: raw=file.read()
if baseline:
    with open(baseline,'rb') as file:
        if file.read()!=raw: raise ValueError('service changed since backup')
text=raw.decode('utf-8')
if '# Managed by WDTT Plus Android deploy\n' not in text:
    text='# Managed by WDTT Plus Android deploy\n# WDTT deploy compatibility: 1\n'+text
link='ExecStartPre=-/usr/bin/env bash -c "ip link show wdtt0 >/dev/null 2>&1 && ip link del wdtt0 2>/dev/null || true"'
prefix='ExecStartPre=-/usr/bin/env bash -c "if command -v iptables >/dev/null 2>&1; then '
def permit(protocol,name):
    command=f'iptables -C INPUT -p {protocol} --dport PORT -m comment --comment WDTT_MANAGED -j ACCEPT 2>/dev/null || iptables -I INPUT -p {protocol} --dport PORT -m comment --comment WDTT_MANAGED -j ACCEPT;'
    return re.escape(command).replace('PORT',f'(?P<{name}>[1-9][0-9]{{0,4}})',1).replace('PORT',f'(?P={name})',1)
old_input=re.escape(prefix)+permit('udp','dtls')+r'\ '+permit('udp','wg')+r'\ '+permit('tcp','ssh')+re.escape(' fi"')
result=[]
starts=0
for line in text.splitlines(keepends=True):
    value=line.rstrip('\r\n')
    if value==link or re.fullmatch(old_input,value): continue
    if value.startswith('ExecStart=/usr/local/bin/wdtt-server ') and not value.endswith('\\') and not re.search(r'(?:^|\s)--?manage-input(?:[=\s]|$)',value):
        line=value+' -manage-input\n'
    if apply_settings=='1' and value.startswith('ExecStart=/usr/local/bin/wdtt-server '):
        starts+=1
        if value.endswith('\\') or not all(p.isdigit() and 1<=int(p)<=65535 for p in (dtls_port,wg_port)) or dtls_port==wg_port:
            raise ValueError('unsupported service port settings')
        def listen(match):
            address=match.group(3)
            if ':' not in address: raise ValueError('unsupported listen address')
            host,port=address.rsplit(':',1)
            if not port.isdigit(): raise ValueError('unsupported listen port')
            return match.group(1)+match.group(2)+host+':'+dtls_port+match.group(2)
        line,n=re.subn(r'(?<!\S)(--?listen(?:=|\s+))(["\x27]?)([^\s"\x27]+)\2',listen,line)
        line,m=re.subn(r'(?<!\S)(--?wg-port(?:=|\s+))(["\x27]?)[0-9]+\2',lambda x:x.group(1)+x.group(2)+wg_port+x.group(2),line)
        if n!=1 or m!=1: raise ValueError('ambiguous service port settings')
    result.append(line)
if apply_settings=='1' and starts!=1: raise ValueError('ambiguous service start command')
data=''.join(result).encode('utf-8')
with open(target,'wb') as file: file.write(data);file.flush();os.fsync(file.fileno())
if expected:
    with open(expected,'xb') as file: file.write(data);file.flush();os.fsync(file.fileno())
WDTT_SAFE_UNIT
    fi
    }
    then
        rm -f -- "$replacement"
        return 1
    fi
    chmod --reference="$WDTT_SYSTEMD_UNIT_PATH" "$replacement"
    mv -f -- "$replacement" "$WDTT_SYSTEMD_UNIT_PATH"
    systemctl daemon-reload
}

# Updating an established app installation must not regenerate the service,
# firewall or sysctl settings with defaults from a different device.
update_preserved_installation() {
    setup_wdtt_binary
    secure_wdtt_service
    sync_wdtt_payload
    if [ "${WDTT_START_SERVICE:-1}" = 0 ]; then
        ! systemctl is-active --quiet wdtt || die "Служба неожиданно запущена другим процессом"
        echo WDTT_INSTALL_SERVICE=inactive
        echo WDTT_INSTALL_RESULT=success
    else
        start_wdtt
    fi
}

# ─── Запуск TARVIS ─────────────────────────────────────────────────────────────
sync_wdtt_payload() {
    sync -f "$WDTT_SERVER_BINARY_PATH"
    sync -f "$WDTT_SYSTEMD_UNIT_PATH"
    sync -f "$WDTT_CONFIG_DIR"
}

start_wdtt() {
    prog 0.90 "Запуск..."
    echo "🚀 Запуск TARVIS Server..."

    if [ ! -f /usr/local/bin/wdtt-server ]; then
        echo "⚠ wdtt-server не установлен — запуск пропущен"
        return 0
    fi

    sync_wdtt_payload
    systemctl restart wdtt

    sleep 2
    local status
    status=$(systemctl is-active wdtt 2>/dev/null || echo "unknown")

    prog 0.95 "Сервер запущен, выполняю итоговую проверку…"

    echo ""
    echo "══════════════════════════════════════════════════════════════"

    if [ "$status" = "active" ]; then
        rm -f "$WDTT_CONFIG_DIR/.android-deploy-preserved"
        echo "✅ Деплой успешно завершён!"
        echo "WDTT_INSTALL_RESULT=success"
        echo "   NAT:  MASQUERADE (стандартный)"
        echo "   DTLS: порт ${DTLS_PORT}"
        echo "   WG:   порт ${WG_PORT}"
        echo "   SSH:  порт ${SSH_PORT}"
    else
        echo "⚠️ Сервис wdtt не запустился. Статус: $status"
        echo "   Последние логи:"
        journalctl -u wdtt -n 7 --no-pager 2>/dev/null | sed 's/^/   >> /'
        die "Сервис wdtt не прошёл проверку запуска"
    fi

    echo "   Логи:   journalctl -u wdtt -f"
    echo "   Статус: systemctl status wdtt"
    echo "══════════════════════════════════════════════════════════════"
    echo ""
}

# ─── Команда: uninstall ──────────────────────────────────────────────────────
do_uninstall() {
    log_step "Удаление TARVIS..."

    systemctl stop wdtt 2>/dev/null || true
    cleanup_wdtt_network || die "Восстановление сети не завершено; установочные файлы и журнал сохранены."
    if ip link show "$WDTT_IFACE" >/dev/null 2>&1; then
        die "Интерфейс wdtt0 не подтвердил владение; удаление остановлено без очистки чужой сети."
    fi
    systemctl disable wdtt 2>/dev/null || true
    rm -f /etc/systemd/system/wdtt.service
    systemctl daemon-reload

    log_info "Старые правила без журнала владения сохранены для проверки администратором"

    rm -f /usr/local/bin/wdtt-server
    secure_preserved_config
    # Historical sysctl files may have administrator edits. Do not delete them
    # or reapply every host sysctl as a side effect of removing WDTT.

    log_info "TARVIS удалён. База доступа сохранена: ${WDTT_CONFIG_DIR}/${WDTT_ACCESS_DB}"
}

# ─── Команда: status ─────────────────────────────────────────────────────────
do_status() {
    echo "Статус TARVIS:"
    echo ""
    if systemctl is-active wdtt &>/dev/null; then
        log_info "Сервис: АКТИВЕН"
    else
        log_warn "Сервис: НЕ АКТИВЕН"
    fi
    if [ -f /usr/local/bin/wdtt-server ]; then
        log_info "Бинарник: установлен"
    else
        log_warn "Бинарник: НЕ найден"
    fi
    if ip link show "$WDTT_IFACE" &>/dev/null; then
        log_info "VPN-интерфейс ($WDTT_IFACE): активен"
    else
        log_warn "VPN-интерфейс ($WDTT_IFACE): не активен"
    fi
}

# ══════════════════════════════════════════════════════════════════════════════
#  MAIN
# ══════════════════════════════════════════════════════════════════════════════
main() {
    echo "╔══════════════════════════════════════════════════════════════╗"
    echo "║       TARVIS Server — Installer v${SCRIPT_VERSION}                    ║"
    echo "║       DTLS: ${DTLS_PORT}  |  WG: ${WG_PORT}  |  SSH: ${SSH_PORT}       ║"
    echo "╚══════════════════════════════════════════════════════════════╝"

    local action="${1:-install}"
    check_root
    validate_port "WDTT_DTLS_PORT" "$DTLS_PORT"
    validate_port "WDTT_WG_PORT" "$WG_PORT"
    validate_port "WDTT_SSH_PORT" "$SSH_PORT"
    validate_runtime_limits

    mkdir -p "$(dirname "$LOG_FILE")"
    echo "=== TARVIS Installer v${SCRIPT_VERSION} — $(date) ===" >> "$LOG_FILE"

    case "$action" in
        status|--status|-s)
            do_status
            ;;
        uninstall|--uninstall|-u)
            require_runtime_tools
            secure_preserved_config
            do_uninstall
            ;;
        install|--install|-i|*)
            validate_deploy_data_mode
            if [ "$WDTT_INSTALL_MODE" = preserve ] && [ -f "$WDTT_SYSTEMD_UNIT_PATH" ]; then
                # The caller holds the shared lock and a verified rollback copy.
                update_preserved_installation
                return
            fi
            detect_os
            install_prerequisites
            require_runtime_tools
            detect_firewall
            wdtt_cleanup
            assert_no_network_collision
            setup_sysctl
            setup_nat_and_firewall
            setup_wdtt_binary
            setup_wdtt_service
            start_wdtt
            ;;
    esac
}

main "$@"
