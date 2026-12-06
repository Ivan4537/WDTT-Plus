package com.wdtt.plus.ui

import com.wdtt.plus.DeviceCheckItem
import com.wdtt.plus.DeviceCheckSeverity

// Capture each rule set once. A failed read must never become a zero count.
internal fun serverRoutingSnapshotScript(): String = """
    IPTABLES_NAT_CHECKED=0
    NAT_RULES="не проверено"
    DIRECT_NAT_ACTIVE=unknown
    WG_NAT_ACTIVE=unknown
    if wdtt_diag_cmd iptables; then
      if IPTABLES_NAT_SNAPSHOT="${'$'}(iptables -t nat -S 2>/dev/null)"; then
        IPTABLES_NAT_CHECKED=1
        NAT_RULES="${'$'}(printf '%s\n' "${'$'}IPTABLES_NAT_SNAPSHOT" | grep -E '^-A ' | grep -Ec 'WDTT|wdtt|MASQUERADE')"
        DIRECT_NAT_ACTIVE=0
        WG_NAT_ACTIVE=0
        printf '%s\n' "${'$'}IPTABLES_NAT_SNAPSHOT" |
          grep -Eq '^-A POSTROUTING .*--comment "?WDTT_MANAGED"? .*MASQUERADE' && DIRECT_NAT_ACTIVE=1
        printf '%s\n' "${'$'}IPTABLES_NAT_SNAPSHOT" |
          grep -Eq '^-A POSTROUTING .*-o wg-wdtt-exit .*--comment "?WDTT_EXIT"? .*MASQUERADE' && WG_NAT_ACTIVE=1
      fi
    fi
    IP_RULES_CHECKED=0
    RULES="не проверено"
    WG_POLICY_RULE_ACTIVE=unknown
    TUN_POLICY_RULE_ACTIVE=unknown
    if wdtt_diag_cmd ip; then
      if IP_RULES_SNAPSHOT="${'$'}(ip rule show 2>/dev/null)"; then
        IP_RULES_CHECKED=1
        RULES="${'$'}(printf '%s\n' "${'$'}IP_RULES_SNAPSHOT" | grep -Ec '(lookup|table) (100|wdtt-exit)([[:space:]]|${'$'})')"
        WG_POLICY_RULE_ACTIVE=0
        TUN_POLICY_RULE_ACTIVE=0
        [ "${'$'}RULES" = "0" ] || WG_POLICY_RULE_ACTIVE=1
        printf '%s\n' "${'$'}IP_RULES_SNAPSHOT" |
          grep -Eq '(lookup|table) 110([[:space:]]|${'$'})' && TUN_POLICY_RULE_ACTIVE=1
      fi
    fi
""".trimIndent()

internal fun serverWireGuardToolsDiagnosticScript(): String = """
    WG_TOOLS_SEVERITY="INFO"
    WG_TOOLS_STATUS="дополнительные возможности"
    case "${'$'}OUT_MODE" in
      warp_free|wireguard_vps|imported_wg)
        if ! wdtt_diag_cmd wg || ! wdtt_diag_cmd wg-quick || [ "${'$'}WG_KERNEL_CODE" != "0" ]; then
          WG_TOOLS_SEVERITY="WARNING"
          WG_TOOLS_STATUS="инструменты выбранного выхода недоступны"
        fi
        ;;
    esac
    wdtt_diag_emit "${'$'}WG_TOOLS_SEVERITY" "WireGuard" "${'$'}WG_TOOLS_STATUS" "${'$'}WG_TOOLS. ${'$'}WG_KERNEL. Интерфейсы wg: ${'$'}{WG_IFACES:-нет или недоступно}. /etc/wireguard/wg-wdtt-exit.conf: ${'$'}(wdtt_diag_file_state /etc/wireguard/wg-wdtt-exit.conf). Основной сервер использует встроенную реализацию WireGuard; wg, wg-quick и модуль ядра нужны для соответствующего дополнительного выхода." "PrivateKey и содержимое конфигов не читаются."
""".trimIndent()

// Project journal messages onto fixed event names before returning anything over
// SSH. Never export addresses, raw errors, credentials or arbitrary log text.
internal fun serverHandshakeDiagnosticsScript(): String = """
    WDTT_HANDSHAKE_EVENTS="Журнал недоступен: нужны journalctl и timeout."
    if wdtt_diag_cmd journalctl && wdtt_diag_cmd timeout; then
      WDTT_HANDSHAKE_EVENTS="${'$'}(
        {
          timeout 3 journalctl -u wdtt.service --since '-5 minutes' -n 200 --no-pager -o short-iso 2>/dev/null
          printf '\nWDTT_DIAG_JOURNAL_EXIT=%s\n' "${'$'}?"
        } | awk '
          /^WDTT_DIAG_JOURNAL_EXIT=[0-9]+${'$'}/ { result=${'$'}0; next }
          {
            event=""
            if (index(${'$'}0, "[WRAP] Отказ: RTP AEAD auth failed from ")) event="WRAP: ключ отклонён"
            else if (index(${'$'}0, "[WRAP] OK: ключ выбран для ")) event="WRAP: ключ принят"
            else if (index(${'$'}0, "[DTLS] Рукопожатие от ") && index(${'$'}0, " не завершено: ")) event="DTLS: рукопожатие не завершено"
            if (event != "") {
              stamp="время недоступно"
              if (${'$'}1 ~ /^[0-9][0-9][0-9][0-9]-[-0-9T:+.]+${'$'}/ && length(${'$'}1) <= 40) stamp=${'$'}1
              rows[count % 5]=stamp " " event
              count++
            }
          }
          END {
            if (result != "WDTT_DIAG_JOURNAL_EXIT=0") {
              print "Журнал не прочитан: ошибка команды или превышено время ожидания."
            } else if (!count) {
              print "Подходящих событий среди последних 200 записей за 5 минут не найдено."
            } else {
              printf "Последние события: "
              start=count > 5 ? count-5 : 0
              for (i=start; i<count; i++) printf "%s; ", rows[i % 5]
              print ""
            }
          }
        '
      )"
    fi
    wdtt_diag_emit "INFO" "Серверные события WRAP/DTLS" "ограниченная выборка за 5 минут" "События всей службы, без привязки к выбранному профилю. ${'$'}WDTT_HANDSHAKE_EVENTS" "Повторите подключение и диагностику сразу после него. Отказ WRAP требует проверки пароля и параметров ключа; отсутствие событий не доказывает потерю пакетов. Для проверки доставки нужен одновременный захват трафика."
""".trimIndent()

internal fun serverConnectionDiagnosticSummary(items: List<DeviceCheckItem>): DeviceCheckItem {
    val service = items.firstOrNull { it.title == "WDTT сервер" || it.title == "TARVIS сервер" }
    val ports = items.firstOrNull { it.title == "Порты активного профиля" }
    val password = items.firstOrNull { it.title == "Пароль подключения" }
    return DeviceCheckItem(
        title = "Итог серверной проверки",
        status = "сквозной путь не проверялся",
        details = "Служба: ${service?.status ?: "не проверена"}. Порты: ${ports?.status ?: "не проверены"}. " +
            "Пароль подключения: ${password?.status ?: "не проверен"}. " +
            "Эта проверка не выполняла подключение телефон → TURN → VPS и DTLS-рукопожатие. " +
            "Совпадение пароля с файлом базы, работающая служба и слушающие порты не подтверждают успешное сквозное подключение.",
        recommendation = if (password?.severity == DeviceCheckSeverity.Error) {
            "Сначала устраните проблему записи доступа, указанную в пункте «Пароль подключения», затем повторите подключение."
        } else {
            "При тайм-ауте сопоставьте журнал приложения, события WRAP/DTLS и захват UDP-трафика на VPS за время одной попытки."
        },
        severity = DeviceCheckSeverity.Info,
    )
}
