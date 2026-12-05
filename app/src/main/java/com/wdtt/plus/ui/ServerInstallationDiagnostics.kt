package com.wdtt.plus.ui

import com.wdtt.plus.DeviceCheckItem
import com.wdtt.plus.DeviceCheckSeverity

internal fun serverInstallationDiagnosticsScript(pathPrefix: String = ""): String = """
    WDTT_INSTALL_PROBE="${'$'}(
      ${standaloneInstallerOwnershipProbeScript(pathPrefix)}
      printf 'WDTT_ANDROID_MARKER_PRESENT=%s\n' "${'$'}android_marker_present"
    )"
    WDTT_INSTALL_TYPE="не определён"
    WDTT_ANDROID_OWNER="${'$'}(printf '%s\n' "${'$'}WDTT_INSTALL_PROBE" | grep -cx 'WDTT_ANDROID_DEPLOY_MANAGED=1')"
    WDTT_STANDALONE_OWNER="${'$'}(printf '%s\n' "${'$'}WDTT_INSTALL_PROBE" | grep -cx 'WDTT_STANDALONE_MANAGED=1')"
    case "${'$'}WDTT_ANDROID_OWNER:${'$'}WDTT_STANDALONE_OWNER" in
      1:0) WDTT_INSTALL_TYPE="Android Deploy" ;;
      0:1)
        if ! printf '%s\n' "${'$'}WDTT_INSTALL_PROBE" | grep -qx 'WDTT_ANDROID_MARKER_PRESENT=1'; then
          WDTT_INSTALL_TYPE="server-installer"
        fi
        ;;
      0:0)
        if printf '%s\n' "${'$'}WDTT_INSTALL_PROBE" | grep -qx 'WDTT_INSTALL_TRACE=0'; then
          WDTT_INSTALL_TYPE="не установлен"
        fi
        ;;
    esac
    wdtt_diag_emit "INFO" "Тип установки" "${'$'}WDTT_INSTALL_TYPE" "Тип определяется по маркерам владельца установки. При отсутствии или конфликте маркеров способ установки не подтверждён." ""
    case "${'$'}WDTT_INSTALL_TYPE" in
      Android\ Deploy)
        wdtt_diag_emit "INFO" "Контракт Android Deploy" "1" "Версия подтверждена маркером совместимости установленной службы." ""
        ;;
      server-installer)
        WDTT_INSTALLER_VERSION="не определена"
        WDTT_INSTALLER_RECORD=${shellQuote(pathPrefix.trimEnd('/') + "/var/lib/wdtt-server-installer/ownership")}
        if [ -f "${'$'}WDTT_INSTALLER_RECORD" ] && [ ! -L "${'$'}WDTT_INSTALLER_RECORD" ]; then
          WDTT_INSTALLER_VALUE="${'$'}(sed -n 's/^installer_version=//p' "${'$'}WDTT_INSTALLER_RECORD" 2>/dev/null)"
          if [ "${'$'}{#WDTT_INSTALLER_VALUE}" -le 32 ] && printf '%s\n' "${'$'}WDTT_INSTALLER_VALUE" | grep -Eq '^[0-9]+\.[0-9]+\.[0-9]+${'$'}'; then
            case "${'$'}WDTT_INSTALLER_VALUE" in *[!0-9.]*) ;; *) WDTT_INSTALLER_VERSION="${'$'}WDTT_INSTALLER_VALUE" ;; esac
          fi
        fi
        wdtt_diag_emit "INFO" "Версия server-installer" "${'$'}WDTT_INSTALLER_VERSION" "Версия, которой выполнена установка, из подтверждённой записи владельца; это не версия wdtt-server." ""
        ;;
    esac
    WDTT_VERSION="не определена"
    WDTT_VERSION_BINARY=${shellQuote(pathPrefix.trimEnd('/') + "/usr/local/bin/wdtt-server")}
    if [ "${'$'}WDTT_INSTALL_TYPE" != "не установлен" ] &&
       [ "${'$'}WDTT_INSTALL_TYPE" != "не определён" ] &&
       [ -f "${'$'}WDTT_VERSION_BINARY" ] && [ ! -L "${'$'}WDTT_VERSION_BINARY" ] &&
       [ -x "${'$'}WDTT_VERSION_BINARY" ] && command -v timeout >/dev/null 2>&1; then
      WDTT_VERSION_OUTPUT="${'$'}(timeout 2 "${'$'}WDTT_VERSION_BINARY" --version 2>/dev/null)"
      WDTT_VERSION_EXIT="${'$'}?"
      if [ "${'$'}WDTT_VERSION_EXIT" = 0 ] &&
         [ "${'$'}{#WDTT_VERSION_OUTPUT}" -le 64 ] &&
         [ -n "${'$'}WDTT_VERSION_OUTPUT" ]; then
        case "${'$'}WDTT_VERSION_OUTPUT" in
          *[!0-9A-Za-z._-]*) ;;
          [0-9]*) WDTT_VERSION="${'$'}WDTT_VERSION_OUTPUT" ;;
        esac
      fi
    fi
    wdtt_diag_emit "INFO" "Версия wdtt-server" "${'$'}WDTT_VERSION" "Проверяется установленный бинарник wdtt-server. Версия приложения и запись установщика не подставляются вместо ответа бинарника." ""
    WDTT_BINARY_SHA="недоступно"
    if [ -f "${'$'}WDTT_VERSION_BINARY" ] && [ ! -L "${'$'}WDTT_VERSION_BINARY" ] &&
       command -v sha256sum >/dev/null 2>&1 && command -v timeout >/dev/null 2>&1; then
      WDTT_BINARY_SHA_OUTPUT="${'$'}(timeout 5 sha256sum "${'$'}WDTT_VERSION_BINARY" 2>/dev/null | cut -d ' ' -f 1)"
      if printf '%s\n' "${'$'}WDTT_BINARY_SHA_OUTPUT" | grep -Eq '^[0-9a-f]{64}${'$'}'; then
        WDTT_BINARY_SHA="${'$'}WDTT_BINARY_SHA_OUTPUT"
      fi
    fi
    wdtt_diag_emit "INFO" "Контрольная сумма wdtt-server" "SHA-256" "${'$'}{WDTT_BINARY_SHA:-недоступно}. Проверяется установленный файл, который может отличаться от уже запущенного процесса после замены бинарника." ""
""".trimIndent()

internal fun withServerIdentityDiagnostics(items: List<DeviceCheckItem>): List<DeviceCheckItem> =
    items + listOf("Версия wdtt-server", "Тип установки").filter { title ->
        items.none { it.title == title }
    }.map { title ->
        DeviceCheckItem(
            title = title,
            status = if (title == "Тип установки") "не определён" else "не определена",
            details = "Сервер не вернул эти сведения в результате проверки.",
            recommendation = "Повторите проверку через SSH. Для получения этих сведений через TARVIS нужна серверная версия с расширенной диагностикой.",
            severity = DeviceCheckSeverity.Info,
        )
    }
