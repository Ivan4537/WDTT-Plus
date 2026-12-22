package com.wdtt.plus.ui

/** Preserve WARP IPv6 when allowed, without changing the host's network policy. */
internal fun freeWarpProfileFunctions(): String = """
    wdtt_warp_detect_family() {
      local disabled
      disabled="${'$'}(sysctl -n net.ipv6.conf.default.disable_ipv6 2>/dev/null || true)"
      # wg-quick recreates the interface, so its defaults matter; all is not a capability flag.
      case "${'$'}disabled" in
        1) WARP_PROFILE_FAMILY=ipv4; WARP_PROFILE_REASON=ipv6_default_disabled;;
        0) WARP_PROFILE_FAMILY=dual; WARP_PROFILE_REASON=ipv6_default_enabled;;
        *) WARP_PROFILE_FAMILY=dual; WARP_PROFILE_REASON=ipv6_state_unknown;;
      esac
    }
    wdtt_warp_render_profile() {
      local input="${'$'}1" output="${'$'}2" mtu="${'$'}3" endpoint="${'$'}{4:-}" family="${'$'}{5:-auto}"
      case "${'$'}family" in
        auto) wdtt_warp_detect_family;;
        ipv4) WARP_PROFILE_FAMILY=ipv4; WARP_PROFILE_REASON=ipv6_start_failed;;
        *) return 2;;
      esac
      umask 077
      if ! awk -v mtu="${'$'}mtu" -v endpoint="${'$'}endpoint" -v family="${'$'}WARP_PROFILE_FAMILY" '
        function ipv4_cidr(value,    count, cidr, octets, i) {
          count=split(value, cidr, "/")
          if (count > 2 || (count == 2 && (cidr[2] !~ /^[0-9]+${'$'}/ || cidr[2] > 32))) return 0
          if (split(cidr[1], octets, "[.]") != 4) return 0
          for (i=1; i<=4; i++) if (octets[i] !~ /^[0-9]+${'$'}/ || octets[i] > 255) return 0
          return 1
        }
        function address_list(value, key,    count, parts, i, item, result) {
          sub(/^[^=]*=/, "", value)
          sub(/[;#].*${'$'}/, "", value)
          count=split(value, parts, ",")
          result=""
          for (i=1; i<=count; i++) {
            item=parts[i]
            gsub(/^[[:space:]]+|[[:space:]]+${'$'}/, "", item)
            if (item != "") {
              if (index(item, ":") != 0) {
                if (family == "ipv4") continue
              } else {
                if (!ipv4_cidr(item)) { invalid_ipv4=1; continue }
                if (key == "Address") has_ipv4=1
                if (key == "AllowedIPs" && item == "0.0.0.0/0") has_default=1
              }
              result=result (result == "" ? "" : ", ") item
            }
          }
          if (result != "") print key " = " result
        }
        { sub(/\r${'$'}/, "") }
        /^[[:space:]]*\[Interface\][[:space:]]*${'$'}/ {
          print "[Interface]"
          print "Table = off"
          print "MTU = " mtu
          in_interface=1; in_peer=0
          next
        }
        /^[[:space:]]*\[Peer\][[:space:]]*${'$'}/ {
          print "[Peer]"
          in_interface=0; in_peer=1
          next
        }
        /^[[:space:]]*\[/ { in_interface=0; in_peer=0 }
        { lower=tolower(${'$'}0) }
        lower ~ /^[[:space:]]*(dns|table|mtu|preup|postup|predown|postdown)[[:space:]]*=/ { next }
        in_interface && lower ~ /^[[:space:]]*address[[:space:]]*=/ {
          address_list(${'$'}0, "Address"); next
        }
        in_peer && lower ~ /^[[:space:]]*allowedips[[:space:]]*=/ {
          address_list(${'$'}0, "AllowedIPs"); next
        }
        in_peer && lower ~ /^[[:space:]]*endpoint[[:space:]]*=/ && endpoint != "" {
          if (!endpoint_written++) print "Endpoint = " endpoint
          next
        }
        { print }
        END { if (invalid_ipv4 || !has_ipv4 || !has_default) exit 2 }
      ' "${'$'}input" >"${'$'}output"; then
        rm -f "${'$'}output"
        WARP_LAST_REASON="profile_without_ipv4_address_or_default_route"
        return 2
      fi
      if [ "${'$'}WARP_PROFILE_FAMILY" = dual ] && ! grep -Eq '^Address[[:space:]]*=.*:' "${'$'}output"; then
        WARP_PROFILE_FAMILY=ipv4
        WARP_PROFILE_REASON=profile_ipv4_only
      fi
    }
    wdtt_warp_profile_phase() {
      case "${'$'}WARP_PROFILE_FAMILY:${'$'}WARP_PROFILE_REASON" in
        ipv4:ipv6_default_disabled) echo ipv4_disabled;;
        ipv4:ipv6_start_failed) echo ipv4_fallback;;
        ipv4:*) echo ipv4_profile;;
        dual:ipv6_state_unknown) echo trying_dual;;
        dual:*)
          if [ -f "${'$'}1" ] && ! grep -Eqi '^[[:space:]]*Address[[:space:]]*=.*:' "${'$'}1"; then
            echo restoring_dual
          else
            echo dual
          fi
          ;;
      esac
    }
    wdtt_warp_family_summary() {
      local state_dir="${'$'}{1:-/etc/wdtt-plus/warp}" family reason
      family="${'$'}(sed -n 's/^WARP_IP_FAMILY=//p' "${'$'}state_dir/ip-family.env" 2>/dev/null | head -n 1)"
      reason="${'$'}(sed -n 's/^WARP_IP_FAMILY_REASON=//p' "${'$'}state_dir/ip-family.env" 2>/dev/null | head -n 1)"
      case "${'$'}family" in
        dual) echo "Профиль WARP: IPv4 + IPv6.";;
        ipv4)
          case "${'$'}reason" in
            ipv6_default_disabled) echo "Профиль WARP: IPv4; IPv6 отключён для новых интерфейсов VPS.";;
            ipv6_start_failed) echo "Профиль WARP: IPv4; сервер отклонил назначение IPv6 при запуске.";;
            *) echo "Профиль WARP: IPv4; в исходном профиле нет IPv6-адреса.";;
          esac
          ;;
        *) echo "Семейство адресов профиля WARP ещё не определено.";;
      esac
    }
    wdtt_warp_save_family_state() {
      local state_dir="${'$'}1" tmp
      tmp="${'$'}(mktemp "${'$'}state_dir/ip-family.XXXXXX")" || return 2
      printf 'WARP_IP_FAMILY=%s\nWARP_IP_FAMILY_REASON=%s\n' \
        "${'$'}WARP_PROFILE_FAMILY" "${'$'}WARP_PROFILE_REASON" >"${'$'}tmp"
      chmod 600 "${'$'}tmp"
      mv -f "${'$'}tmp" "${'$'}state_dir/ip-family.env"
    }
""".trimIndent()

/** Installed with the automatic WARP service, so reboot/watchdog starts also adapt to host changes. */
internal fun freeWarpStartupFunctions(): String = freeWarpProfileFunctions() + "\n" +
    wireGuardExitDiagnosticFunctions() + "\n" + """
    wdtt_warp_start_phase() {
      printf '%s\n' "${'$'}2" >>"${'$'}1/start-progress" || true
    }
    wdtt_warp_start() {
      local config="${'$'}1" state_dir="${'$'}2" saved_config="${'$'}3"
      local source mtu endpoint tmp log safe_log status code attempt family=auto
      rm -f "${'$'}state_dir/start-progress"
      (umask 077; : >"${'$'}state_dir/start-progress")
      wdtt_warp_start_phase "${'$'}state_dir" detecting
      source="${'$'}state_dir/wgcf-profile.raw.conf"
      if [ ! -f "${'$'}source" ]; then
        install -m 600 "${'$'}config" "${'$'}source" || return 2
      fi
      mtu="${'$'}(sed -n 's/^[[:space:]]*MTU[[:space:]]*=[[:space:]]*//Ip' "${'$'}config" | head -n 1)"
      printf '%s' "${'$'}mtu" | grep -Eq '^(12[89][0-9]|1[3-4][0-9][0-9]|1500)${'$'}' || mtu=1280
      endpoint="${'$'}(sed -n 's/^[[:space:]]*Endpoint[[:space:]]*=[[:space:]]*//Ip' "${'$'}config" | head -n 1)"
      # Both attempts belong to this one activation; phases never claim a verified exit.
      for attempt in 1 2; do
        tmp="${'$'}(mktemp "${'$'}state_dir/wgcf-start.XXXXXX")" || return 2
        wdtt_warp_render_profile "${'$'}source" "${'$'}tmp" "${'$'}mtu" "${'$'}endpoint" "${'$'}family" || {
          echo "WireGuard: configuration parsing error (не удалось подготовить профиль WARP)."
          return 2
        }
        wdtt_warp_start_phase "${'$'}state_dir" "${'$'}(wdtt_warp_profile_phase "${'$'}config")"
        if ! install -m 600 "${'$'}tmp" "${'$'}config" ||
           ! install -m 600 "${'$'}tmp" "${'$'}saved_config" ||
           ! install -m 600 "${'$'}tmp" "${'$'}state_dir/wgcf-profile.conf"; then
          rm -f "${'$'}tmp"
          return 2
        fi
        rm -f "${'$'}tmp"
        log="${'$'}(mktemp "${'$'}state_dir/wgcf-start-log.XXXXXX")" || return 2
        status=0
        wg-quick up "${'$'}WDTT_WG_IFACE" >"${'$'}log" 2>&1 || status=${'$'}?
        safe_log="${'$'}(wdtt_wg_sanitize_log <"${'$'}log")"
        rm -f "${'$'}log"
        printf '%s\n' "${'$'}safe_log"
        if [ "${'$'}status" = 0 ]; then
          wdtt_warp_save_family_state "${'$'}state_dir" || return 2
          echo WDTT_WARP_INTERFACE_READY=1
          wdtt_warp_family_summary "${'$'}state_dir"
          wdtt_warp_start_phase "${'$'}state_dir" "ready_${'$'}WARP_PROFILE_FAMILY"
          return 0
        fi
        code="${'$'}(wdtt_wg_failure_code "${'$'}safe_log")"
        case "${'$'}code" in
          wireguard_exit_ipv6_disabled|wireguard_exit_ipv6_unavailable)
            if [ "${'$'}attempt" = 1 ] && [ "${'$'}WARP_PROFILE_FAMILY" = dual ]; then
              echo "WARP: назначение IPv6 отклонено сервером; автоматически повторяю запуск с IPv4."
              wg-quick down "${'$'}WDTT_WG_IFACE" >/dev/null 2>&1 || true
              family=ipv4
              continue
            fi
            ;;
        esac
        return "${'$'}status"
      done
      return 2
    }
""".trimIndent()
