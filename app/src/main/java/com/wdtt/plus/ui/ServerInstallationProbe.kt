package com.wdtt.plus.ui

/** Empty directories left by older status checks do not establish installation ownership. */
internal fun serverInstallationFileHelpers(): String = """
    wdtt_path_present() { [ -e "${'$'}1" ] || [ -L "${'$'}1" ]; }
    wdtt_config_directory_safe() {
      [ -d "${'$'}1" ] && [ ! -L "${'$'}1" ] || return 1
      [ "${'$'}(stat -c %u "${'$'}1")" = "${'$'}(id -u)" ] || return 1
      case "${'$'}(stat -c %a "${'$'}1")" in [0-7][0145][0145]) return 0;; *) return 1;; esac
    }
    wdtt_config_state_present() {
      local path="${'$'}1" entry
      wdtt_path_present "${'$'}path" || return 1
      wdtt_config_directory_safe "${'$'}path" || return 0
      # Only the exact empty layout created by historical outbound status is harmless.
      entry="${'$'}(find "${'$'}path" -mindepth 1 -maxdepth 1 ! -name outbound -print -quit)" || return 0
      [ -z "${'$'}entry" ] || return 0
      if wdtt_path_present "${'$'}path/outbound"; then
        wdtt_config_directory_safe "${'$'}path/outbound" || return 0
        entry="${'$'}(find "${'$'}path/outbound" -mindepth 1 -maxdepth 1 -print -quit)" || return 0
        [ -z "${'$'}entry" ] || return 0
      fi
      return 1
    }
    wdtt_installer_state_present() {
      local path="${'$'}1" entry
      wdtt_path_present "${'$'}path" || return 1
      [ -d "${'$'}path" ] && [ ! -L "${'$'}path" ] || return 0
      entry="${'$'}(find "${'$'}path" -mindepth 1 -maxdepth 1 -print -quit)" || {
        echo 'error: не удалось проверить состояние установщика' >&2; exit 2;
      }
      [ -n "${'$'}entry" ]
    }
""".trimIndent()

internal fun serverInstallationTraceProbeScript(pathPrefix: String = ""): String {
    val prefix = pathPrefix.trimEnd('/')
    fun path(value: String) = shellQuote(prefix + value)
    return "set -euo pipefail\n" + serverInstallationFileHelpers() + "\n" + """
        printf 'WDTT_INSTALL_PROBE_VERSION=2\n'
        wdtt_flag() { if "${'$'}@"; then printf '1'; else printf '0'; fi; }
        printf 'SERVICE=%s\n' "${'$'}(wdtt_flag wdtt_path_present ${path("/etc/systemd/system/wdtt.service")})"
        if wdtt_path_present ${path("/lib/systemd/system/wdtt.service")} || wdtt_path_present ${path("/run/systemd/system/wdtt.service")}; then
          echo SERVICE_ALTERNATE=1
        else echo SERVICE_ALTERNATE=0; fi
        printf 'BINARY=%s\n' "${'$'}(wdtt_flag wdtt_path_present ${path("/usr/local/bin/wdtt-server")})"
        printf 'CONFIG_DIR=%s\n' "${'$'}(wdtt_flag wdtt_path_present ${path("/etc/wdtt")})"
        printf 'ACCESS_DB=%s\n' "${'$'}(wdtt_flag wdtt_path_present ${path("/etc/wdtt/passwords.json")})"
        printf 'WG_KEYS=%s\n' "${'$'}(wdtt_flag wdtt_path_present ${path("/etc/wdtt/wg-keys.dat")})"
        printf 'INTERFACE=%s\n' "${'$'}(wdtt_flag wdtt_path_present ${path("/sys/class/net/wdtt0")})"
        if wdtt_installer_state_present ${path("/var/lib/wdtt-server-installer")}; then
          echo INSTALLER_STATE=1
        else echo INSTALLER_STATE=0; fi
        printf 'RUNTIME_SOCKET=%s\n' "${'$'}(wdtt_flag wdtt_path_present ${path("/run/wdtt/admin.sock")})"
        printf 'SYSCTL=%s\n' "${'$'}(wdtt_flag wdtt_path_present ${path("/etc/sysctl.d/99-wdtt.conf")})"
        wdtt_active="${'$'}(systemctl is-active wdtt 2>/dev/null)" || {
          case "${'$'}wdtt_active" in inactive|failed|unknown) ;; *) echo 'error: состояние службы не подтверждено'; exit 2;; esac
        }
        printf 'ACTIVE=%s\n' "${'$'}wdtt_active"
    """.trimIndent() + "\n" + standaloneInstallerOwnershipProbeScript(pathPrefix)
}
