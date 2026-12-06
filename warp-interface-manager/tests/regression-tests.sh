#!/usr/bin/env bash
# Parser and input regressions without system services, network changes or downloads.
# Callbacks and globals are consumed by the sourced manager.
# shellcheck disable=SC2034,SC2317
set -euo pipefail
ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
export WIM_SOURCE_ONLY=1 WIM_TEST_MODE=1
# shellcheck source=../warp-interface-manager.sh disable=SC1091
source "$ROOT_DIR/warp-interface-manager.sh"
fail() { printf 'FAIL: %s\n' "$*" >&2; exit 1; }
fixture="$(mktemp -d)"
trap 'rm -rf -- "$fixture"' EXIT
iptables-save() { printf '%s\n' "$iptables_rules"; return "${iptables_result:-0}"; }
nft() { printf '%s\n' "$nft_rules"; return "${nft_result:-0}"; }
iptables_rules=$'*filter\n-A FORWARD -i mrttraw0 -m comment --comment MRTT_MANAGED -j ACCEPT\n-A FORWARD -o mrttraw0 -m comment --comment "VPN forwarding" -j ACCEPT\nCOMMIT'
nft_rules='table ip filter {
    chain FORWARD {
        type filter hook forward priority filter; policy drop;
        iifname "mrttraw0" counter packets 470 bytes 115032 accept
        oifname "mrttraw0" counter packets 0 bytes 0 accept comment "VPN forwarding"
    }
}'
if iface_has_foreign_firewall_rules mrttraw0; then fail 'обычные разрешающие правила VPN защищают интерфейс'; fi

# A comment cannot exempt restrictive, routing or unknown rules.
for rule in \
    '-A FORWARD -i mrttraw0 -m comment --comment MRTT_MANAGED -j DROP' \
    '-A FORWARD -i mrttraw0 -j REJECT' \
    '-A FORWARD -i mrttraw0 -j MARK --set-mark 1' \
    '-A FORWARD -i mrttraw0 -j CONNMARK --restore-mark' \
    '-A FORWARD -i mrttraw0 -j ANOTHER_CHAIN' \
    '-A FORWARD -i mrttraw0 -s 10.1.0.0/16 -j ACCEPT' \
    '-A FORWARD -i mrttraw0 -o eth0 -j ACCEPT' \
    '-A OTHER -i mrttraw0 -j ACCEPT'; do
    iptables_rules=$(printf '*filter\n%s\nCOMMIT' "$rule")
    iface_has_foreign_firewall_rules mrttraw0 || fail "пропущено iptables: $rule"
done
iptables_rules=$'*nat\n-A POSTROUTING -o mrttraw0 -m comment --comment MRTT_MANAGED -j MASQUERADE\nCOMMIT'
iface_has_foreign_firewall_rules mrttraw0 || fail 'пропущен сторонний NAT'
iptables_rules=$'*mangle\n-A FORWARD -i mrttraw0 -j ACCEPT\nCOMMIT'
iface_has_foreign_firewall_rules mrttraw0 || fail 'исключение применено к таблице mangle'
iptables_rules=$'*filter\nCOMMIT'
for rule in \
    'iifname "mrttraw0" drop comment "MRTT_MANAGED"' \
    'iifname "mrttraw0" meta mark set 1' \
    'iifname "mrttraw0" ct mark set 1' \
    'iifname "mrttraw0" jump other' \
    'iifname "mrttraw0" dnat to 10.0.0.1' \
    'iifname "mrttraw0" ip saddr 10.0.0.0/8 accept' \
    'iifname "mrttraw0" counter packets broken bytes 0 accept'; do
    nft_rules=$(printf 'table ip filter {\n chain FORWARD {\n iifname "mrttraw0" counter accept\n %s\n }\n}' "$rule")
    iface_has_foreign_firewall_rules mrttraw0 || fail "пропущено nftables: $rule"
done
for context in 'table ip another' 'table bridge filter' 'table ip filter'; do
    chain=FORWARD
    [[ "$context" != 'table ip filter' ]] || chain=OTHER
    nft_rules=$(printf '%s {\n chain %s {\n iifname "mrttraw0" accept\n }\n}' "$context" "$chain")
    iface_has_foreign_firewall_rules mrttraw0 || fail 'исключение применено вне filter/FORWARD'
done

# Read all inspection output: an early awk exit must not mask risk with SIGPIPE.
nft_rules=''
iptables_rules=$(printf '*filter\n-A FORWARD -i mrttraw0 -j DROP\n'; for ((i=0;i<5000;i++)); do printf '%s\n' '-A FORWARD -i other0 -j ACCEPT'; done; printf 'COMMIT\n')
iface_has_foreign_firewall_rules mrttraw0 || fail 'большой ruleset скрывает риск'
iptables_rules=$'*filter\n-A FORWARD -i mrttraw0 -j ACCEPT\nCOMMIT'
iptables_result=1
iface_has_foreign_firewall_rules mrttraw0 || fail 'ошибка iptables-save принята за отсутствие риска'
iptables_result=0; nft_result=1
iface_has_foreign_firewall_rules mrttraw0 || fail 'ошибка nft принята за отсутствие риска'
nft_result=0
(
    awk() { return 2; }
    iface_has_foreign_firewall_rules mrttraw0 || fail 'ошибка анализатора принята за отсутствие риска'
)

# No diagnostic write may precede ownership/symlink validation at service startup.
(
    CONFIG_DIR="$fixture/owned"; OWNER_FILE="$CONFIG_DIR/owner"
    mkdir -p "$CONFIG_DIR" "$fixture/foreign"
    printf '%s\n' "$OWNER_VALUE" >"$OWNER_FILE"
    DATA_DIR="$fixture/unsafe-data"; HEALTH_FILE="$DATA_DIR/health.env"
    ln -s "$fixture/foreign" "$DATA_DIR"
    chmod 755 "$fixture/foreign"
    service_up_steps() { : >"$fixture/unexpected-start"; }
    if service_up >"$fixture/unsafe-error" 2>&1; then fail 'запуск принял чужой каталог по symlink'; fi
    [[ ! -e "$fixture/foreign/health.env" && ! -e "$fixture/unexpected-start" ]] || fail 'запись до проверки владения'
    [[ "$(stat -c '%a' "$fixture/foreign")" == 755 ]] || fail 'изменены права чужого каталога'
)

# Exercise the actual host-mode confirmation; no routing commands are executed.
check_full_host_routing_is_clear() { return 0; }
detect_ssh_ports() { printf '22'; }
ip_rule_supports_ports() { return 0; }
for phrase in 'ВЕСЬ ТРАФИК' ' ВЕСЬ ТРАФИК ' $'\tВЕСЬ ТРАФИК\r' $'\u00a0ВЕСЬ\u00a0ТРАФИК\u202f'; do
    choose_routing_mode <<<"$(printf '2\n%s\n\n0\n' "$phrase")" >"$fixture/menu" 2>&1 || fail 'отклонено подтверждение с внешними пробелами'
    [[ "$CHOSEN_ROUTING_MODE" == host && "$CHOSEN_IFACE" == - ]] || fail 'не выбран режим хоста'
done
if choose_routing_mode <<< $'2\nвесь трафик\n0\n' >"$fixture/menu" 2>&1; then
    fail 'подтверждение принято без требуемой фразы'
else
    [[ $? == 2 ]] || fail 'неверный код отмены'
fi
grep -q 'подтверждение не совпало' "$fixture/menu" || fail 'неверное подтверждение отклонено молча'
if choose_routing_mode <<< $'2\n' >"$fixture/menu" 2>&1; then fail 'EOF принят за подтверждение'; fi

# Latest stable wgcf is fetched on every explicit update, never on runtime health.
(
    require_root() { :; }; is_installed() { return 0; }; acquire_lock() { :; }
    ensure_owned_paths_are_safe() { :; }; install_dependencies() { :; }
    CONFIG_DIR="$fixture/config"; WGCF_VERSION_FILE="$CONFIG_DIR/wgcf-version"
    WGCF_BIN="$fixture/bin/wgcf"; ACCOUNT_FILE="$fixture/no-account"
    LOG_DIR="$fixture/log"; EVENT_LOG="$LOG_DIR/events.log"; INSTALL_LOG="$LOG_DIR/install.log"
    download_latest_stable_wgcf() {
        printf 'latest\n' >>"$fixture/updates"
        printf '#!/bin/sh\nexit 0\n' >"$1/wgcf"
        WGCF_RELEASE_VERSION=9.8.7
        WGCF_RELEASE_SHA256="$(sha256sum "$1/wgcf" | awk '{print $1}')"
    }
    update_wgcf >/dev/null
    update_wgcf >/dev/null
    [[ "$(wc -l <"$fixture/updates")" == 2 ]] || fail 'повторное обновление пропустило проверку актуальности'
    [[ "$(installed_wgcf_version)" == 9.8.7 ]] || fail 'не сохранена проверенная версия wgcf'
    perform_warp_test() { :; }; managed_routing_is_good() { :; }; write_health() { :; }
    ROUTING_MODE=interface
    health_is_good
    [[ "$(wc -l <"$fixture/updates")" == 2 ]] || fail 'проверка здоровья обновляет wgcf'
)
printf 'OK: firewall, подтверждения и проверка актуальности wgcf.\n'
