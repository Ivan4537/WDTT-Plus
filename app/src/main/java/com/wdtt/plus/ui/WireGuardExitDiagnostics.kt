package com.wdtt.plus.ui

/** Read-only failure evidence, shared by activation, WARP repair and server diagnostics. */
internal fun wireGuardExitDiagnosticFunctions(): String = """
    wdtt_wg_sanitize_log() {
      sed -E \
        -e '/key.*(length|format|invalid)|(invalid|incorrect).*key/Ic\WireGuard: некорректный ключ (значение скрыто)' \
        -e '/line unrecognized|configuration parsing error/Ic\WireGuard: configuration parsing error (значения скрыты)' \
        -e '/(private|preshared)[[:space:]_-]*key|password|token|secret|authorization/Ic\[строка с секретом скрыта]' \
        -e 's/[A-Za-z0-9+\/_-]{40,}={0,2}/(скрыто)/g' \
        -e 's/[[:cntrl:]]/ /g'
    }
    wdtt_wg_failure_code() {
      printf '%s\n' "${'$'}1" | awk '
        BEGIN { code="wireguard_exit_service_inactive" }
        {
          line=tolower(${'$'}0)
          if (line == "wdtt_warp_interface_ready=1") code="wireguard_exit_service_inactive"
          if (line ~ /\[#\][[:space:]]/) ipv6_address=(line ~ /ip -6 address add /)
          if (line ~ /error:|rtnetlink answers:|fatal:/) code="wireguard_exit_service_inactive"
          if (line ~ /ipv6.*(is disabled|disabled on this device)/)
            code="wireguard_exit_ipv6_disabled"
          else if (ipv6_address && line ~ /(address family|protocol|operation) not supported/)
            code="wireguard_exit_ipv6_unavailable"
          else if (line ~ /unknown device type|unable to access interface: protocol not supported/)
            code="wireguard_exit_not_supported"
          else if (line ~ /line unrecognized|configuration parsing error|некорректный ключ/)
            code="wireguard_exit_config_invalid"
        }
        END { print code }
      '
    }
    wdtt_wg_ipv6_state() {
      local name value
      printf 'IPv6:'
      for name in all default wg-wdtt-exit; do
        value="${'$'}(sysctl -n "net.ipv6.conf.${'$'}name.disable_ipv6" 2>/dev/null || true)"
        case "${'$'}value" in 0|1) ;; *) value="недоступно";; esac
        printf ' %s.disable_ipv6=%s;' "${'$'}name" "${'$'}value"
      done
      printf '\n'
    }
    wdtt_wg_capture_start_failure() {
      local since="${'$'}{1:-}" invocation log
      # Use the current invocation, not an older failure of the same unit.
      invocation="${'$'}(systemctl show wdtt-wg-exit.service -p InvocationID --value 2>/dev/null || true)"
      if printf '%s' "${'$'}invocation" | grep -Eq '^[0-9a-f]{32}${'$'}' &&
         [ "${'$'}invocation" != 00000000000000000000000000000000 ]; then
        if [ -n "${'$'}since" ]; then
          log="${'$'}(journalctl -u wdtt-wg-exit.service "_SYSTEMD_INVOCATION_ID=${'$'}invocation" --since "${'$'}since" -n 40 --no-pager -o cat 2>/dev/null || true)"
        else
          log="${'$'}(journalctl -b -u wdtt-wg-exit.service "_SYSTEMD_INVOCATION_ID=${'$'}invocation" -n 40 --no-pager -o cat 2>/dev/null || true)"
        fi
      elif [ -n "${'$'}since" ]; then
        log="${'$'}(journalctl -u wdtt-wg-exit.service --since "${'$'}since" -n 40 --no-pager -o cat 2>/dev/null || true)"
      else
        log="${'$'}(journalctl -b -u wdtt-wg-exit.service -n 40 --no-pager -o cat 2>/dev/null || true)"
      fi
      if [ -z "${'$'}log" ] && [ -n "${'$'}since" ]; then
        log="${'$'}(journalctl -u wdtt-wg-exit.service --since "${'$'}since" -n 40 --no-pager -o cat 2>/dev/null || true)"
      fi
      WDTT_WG_FAILURE_LOG="${'$'}(printf '%s\n' "${'$'}log" | wdtt_wg_sanitize_log | tail -c 4000)"
      WDTT_WG_FAILURE_CODE="${'$'}(wdtt_wg_failure_code "${'$'}WDTT_WG_FAILURE_LOG")"
      WDTT_WG_IPV6_STATE="${'$'}(wdtt_wg_ipv6_state)"
    }
    wdtt_wg_print_start_failure() {
      printf '%s\n' "${'$'}WDTT_WG_IPV6_STATE"
      # Put the actual error before the complete journal so bounded UI excerpts retain it.
      printf '%s\n' "${'$'}WDTT_WG_FAILURE_LOG" |
        grep -Ei 'error:|RTNETLINK|disabled|not supported|unknown device|unrecognized|parsing|некорректный' | head -n 4 || true
      if [ -n "${'$'}WDTT_WG_FAILURE_LOG" ]; then
        printf 'Журнал последнего запуска WireGuard:\n%s\n' "${'$'}WDTT_WG_FAILURE_LOG"
      else
        echo "Журнал запуска WireGuard недоступен."
      fi
    }
""".trimIndent()
