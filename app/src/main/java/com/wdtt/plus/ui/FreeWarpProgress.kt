package com.wdtt.plus.ui

/** Forward bounded service phases to the existing SSH progress channel. */
internal fun freeWarpProgressFunctions(): String = """
    wdtt_warp_progress_message() {
      case "${'$'}1" in
        detecting) echo "Определяю доступность IPv6 для WARP...";;
        dual) echo "Запускаю WARP с IPv4 и IPv6...";;
        restoring_dual) echo "IPv6 снова разрешён. Восстанавливаю профиль WARP с IPv4 и IPv6...";;
        trying_dual) echo "Доступность IPv6 заранее не определена. Проверяю запуск WARP с IPv4 и IPv6...";;
        ipv4_disabled) echo "IPv6 отключён для новых интерфейсов VPS. Запускаю WARP с IPv4...";;
        ipv4_profile) echo "В исходном профиле WARP только IPv4. Запускаю его...";;
        ipv4_fallback) echo "Сервер отклонил IPv6. Автоматически продолжаю включение WARP с IPv4...";;
        ready_dual) echo "Интерфейс WARP с IPv4 и IPv6 поднят. Проверяю маршруты и выход в интернет...";;
        ready_ipv4) echo "Интерфейс WARP с IPv4 поднят. Проверяю маршруты и выход в интернет...";;
        *) return 1;;
      esac
    }
    wdtt_warp_profile_progress() {
      local phase message
      phase="${'$'}(wdtt_warp_profile_phase "${'$'}2")"
      message="${'$'}(wdtt_warp_progress_message "${'$'}phase")" || return 0
      printf 'WDTT_PROGRESS|%s|%s\n' "${'$'}1" "${'$'}message"
    }
    wdtt_warp_read_start_progress() {
      local file="${'$'}1" progress="${'$'}2" phase message index=0
      [ -f "${'$'}file" ] || return 0
      # Only fixed phase codes are accepted; never forward arbitrary service output.
      while IFS= read -r phase; do
        index=${'$'}((index + 1))
        [ "${'$'}index" -gt "${'$'}WARP_PROGRESS_SEEN" ] || continue
        message="${'$'}(wdtt_warp_progress_message "${'$'}phase")" || continue
        printf 'WDTT_PROGRESS|%s|%s\n' "${'$'}progress" "${'$'}message"
      done <<WDTT_WARP_PHASES
    ${'$'}(head -n 16 "${'$'}file" 2>/dev/null)
    WDTT_WARP_PHASES
      WARP_PROGRESS_SEEN="${'$'}index"
    }
    wdtt_warp_service_action() {
      local progress="${'$'}1" logfile="${'$'}2" dir="${'$'}{WARP_DIR:-/etc/wdtt-plus/warp}"
      local pid status=0
      shift 2
      rm -f "${'$'}dir/start-progress"
      WARP_PROGRESS_SEEN=0
      systemctl "${'$'}@" >"${'$'}logfile" 2>&1 &
      pid=${'$'}!
      while kill -0 "${'$'}pid" 2>/dev/null; do
        wdtt_warp_read_start_progress "${'$'}dir/start-progress" "${'$'}progress"
        sleep 1
      done
      wait "${'$'}pid" || status=${'$'}?
      wdtt_warp_read_start_progress "${'$'}dir/start-progress" "${'$'}progress"
      rm -f "${'$'}dir/start-progress"
      return "${'$'}status"
    }
""".trimIndent()
