package com.wdtt.plus.ui

internal const val WGCF_VERSION = "2.3.1"
internal const val WGCF_LINUX_AMD64_SHA256 = "4fb7a136aa470ece11d17949c7db07b040ec9c604742dc8680bcf1889f85d0c8"
internal const val WGCF_LINUX_AMD64_URL =
    "https://github.com/ViRb3/wgcf/releases/download/v$WGCF_VERSION/wgcf_${WGCF_VERSION}_linux_amd64"
internal const val WGCF_LATEST_RELEASE_API = "https://api.github.com/repos/ViRb3/wgcf/releases/latest"

internal fun wgcfToolManagementScript(): String = wireGuardExitDiagnosticFunctions() + "\n" + """
    WGCF_BASELINE_VERSION='$WGCF_VERSION'
    WGCF_BASELINE_URL='$WGCF_LINUX_AMD64_URL'
    WGCF_BASELINE_SHA256='$WGCF_LINUX_AMD64_SHA256'
    WGCF_LATEST_API='$WGCF_LATEST_RELEASE_API'
    WGCF_BIN=/usr/local/bin/wgcf
    WGCF_STATE_DIR=/etc/wdtt-plus/warp

    wdtt_wgcf_compatible() {
      local candidate="${'$'}1" help flag
      [ -x "${'$'}candidate" ] || return 1
      help="${'$'}("${'$'}candidate" register --help 2>&1)" || return 1
      for flag in --accept-tos --name --model; do
        printf '%s\n' "${'$'}help" | grep -q -- "${'$'}flag" || return 1
      done
      help="${'$'}("${'$'}candidate" generate --help 2>&1)" || return 1
      printf '%s\n' "${'$'}help" | grep -q -- '--profile' || return 1
      "${'$'}candidate" status --help >/dev/null 2>&1 || return 1
    }

    wdtt_wgcf_registration_error() {
      local log="${'$'}1"
      if grep -Eqi '(^|[^0-9])429([^0-9]|${'$'})|too many requests|rate.?limit' "${'$'}log"; then
        echo warp_registration_rate_limited
      elif grep -Eqi 'x509|certificate (has expired|is not yet valid|signed by unknown authority)|certificate verify' "${'$'}log"; then
        echo warp_registration_certificate_failed
      elif grep -Eqi 'tls handshake timeout|ssl connection timeout|handshake failure|remote error: tls' "${'$'}log"; then
        echo warp_registration_tls_failed
      elif grep -Eqi 'no such host|temporary failure in name resolution|server misbehaving|name or service not known' "${'$'}log"; then
        echo warp_registration_dns_failed
      elif grep -Eqi 'i/o timeout|context deadline exceeded|connection timed out|connection reset|connection refused|network is unreachable|no route to host' "${'$'}log"; then
        echo warp_registration_network_failed
      elif grep -Eqi '(^|[^0-9])(401|403)([^0-9]|${'$'})|forbidden|access denied|error 1020' "${'$'}log"; then
        echo warp_registration_rejected
      elif grep -Eqi '(^|[^0-9])5[0-9][0-9]([^0-9]|${'$'})|internal server error|bad gateway|service unavailable|gateway timeout' "${'$'}log"; then
        echo warp_registration_service_failed
      else
        echo warp_registration_failed
      fi
    }

    wdtt_wgcf_validate_profile() {
      local profile="${'$'}1"
      [ -f "${'$'}profile" ] && [ ! -L "${'$'}profile" ] &&
        [ "${'$'}(wc -c <"${'$'}profile")" -le 65536 ] || return 1
      # Parse every section/key before wg-quick can see the file. Values stay private.
      awk '
        function ipv4_cidr(value,    cidr, octets, count, i) {
          count=split(value, cidr, "/")
          if (count > 2 || (count == 2 && (cidr[2] !~ /^[0-9]+${'$'}/ || cidr[2] > 32))) return 0
          if (split(cidr[1], octets, "[.]") != 4) return 0
          for (i=1; i<=4; i++) if (octets[i] !~ /^[0-9]+${'$'}/ || octets[i] > 255) return 0
          return 1
        }
        { sub(/\r${'$'}/, ""); line=${'$'}0; sub(/^[[:space:]]*/, "", line); sub(/[[:space:]]*${'$'}/, "", line) }
        line == "" || line ~ /^[#;]/ { next }
        tolower(line) == "[interface]" { section="interface"; interfaces++; next }
        tolower(line) == "[peer]" { section="peer"; peers++; next }
        {
          split_at=index(line, "=")
          if (!split_at) { bad=1; next }
          key=tolower(substr(line, 1, split_at-1)); sub(/[[:space:]]*${'$'}/, "", key)
          value=substr(line, split_at+1); sub(/^[[:space:]]*/, "", value)
          if (value == "" || value ~ /[[:cntrl:]]/) bad=1
          if (section == "interface") {
            if (key !~ /^(privatekey|address|dns|mtu|table)$/) bad=1
            if (key == "privatekey") {
              private_key++
              if (length(value) != 44 || value !~ /^[A-Za-z0-9+\/]+=${'$'}/) bad=1
            }
            if (key == "address") {
              count=split(value, addresses, ",")
              for (i=1; i<=count; i++) {
                gsub(/^[[:space:]]+|[[:space:]]+${'$'}/, "", addresses[i])
                if (!index(addresses[i], ":")) {
                  if (ipv4_cidr(addresses[i])) address=1
                  else bad=1
                }
              }
            }
          } else if (section == "peer") {
            if (key !~ /^(publickey|presharedkey|allowedips|endpoint|persistentkeepalive)$/) bad=1
            if (key == "publickey") {
              public_key++
              if (length(value) != 44 || value !~ /^[A-Za-z0-9+\/]+=${'$'}/) bad=1
            }
            if (key == "endpoint") {
              endpoint++
              endpoint_count=split(value, endpoint_parts, ":")
              port=endpoint_parts[endpoint_count]
              if (value ~ /[[:space:]]/ || endpoint_count < 2 || port !~ /^[0-9]+${'$'}/ || port < 1 || port > 65535) bad=1
            }
            if (key == "allowedips" && value ~ /(^|,[[:space:]]*)0[.]0[.]0[.]0\/0([[:space:]]*,|[[:space:]]*${'$'})/) default_route=1
          } else bad=1
        }
        END { exit (bad || interfaces != 1 || peers != 1 || private_key != 1 || public_key != 1 || endpoint != 1 || !address || !default_route) }
      ' "${'$'}profile"
    }

    wdtt_wgcf_generate() {
      local binary="${'$'}1" account="${'$'}2" output="${'$'}3" help
      help="${'$'}("${'$'}binary" generate --help 2>&1)" || return 1
      if printf '%s\n' "${'$'}help" | grep -q -- '--keepalive'; then
        "${'$'}binary" --config "${'$'}account" generate --profile "${'$'}output" --keepalive=25
      else
        "${'$'}binary" --config "${'$'}account" generate --profile "${'$'}output"
      fi
    }

    wdtt_fetch_wgcf_release() {
      local version="${'$'}1" tag file base expected actual matches
      tag="v${'$'}version"
      file="wgcf_${'$'}{version}_linux_amd64"
      base="https://github.com/ViRb3/wgcf/releases/download/${'$'}tag"
      curl -fsSL --proto '=https' --proto-redir '=https' --max-filesize 1048576 --retry 2 --connect-timeout 12 --max-time 60 "${'$'}base/checksums.txt" -o "${'$'}WGCF_TMP/checksums.txt" || return 1
      matches="${'$'}(awk -v name="${'$'}file" '${'$'}2 == name || ${'$'}2 == "*" name { n++ } END { print n+0 }' "${'$'}WGCF_TMP/checksums.txt")"
      [ "${'$'}matches" = 1 ] || return 1
      expected="${'$'}(awk -v name="${'$'}file" '${'$'}2 == name || ${'$'}2 == "*" name {print tolower(${'$'}1)}' "${'$'}WGCF_TMP/checksums.txt")"
      printf '%s' "${'$'}expected" | grep -Eq '^[a-f0-9]{64}${'$'}' || return 1
      [ "${'$'}version" != "${'$'}WGCF_BASELINE_VERSION" ] || [ "${'$'}expected" = "${'$'}WGCF_BASELINE_SHA256" ] || return 1
      actual="${'$'}(sha256sum "${'$'}WGCF_BIN" 2>/dev/null | awk '{print ${'$'}1}')"
      if [ "${'$'}actual" = "${'$'}expected" ] && wdtt_wgcf_compatible "${'$'}WGCF_BIN"; then
        WGCF_SELECTED_VERSION="${'$'}version"
        WGCF_SELECTED_SHA256="${'$'}actual"
        return 0
      fi
      curl -fsSL --proto '=https' --proto-redir '=https' --max-filesize 67108864 --retry 2 --connect-timeout 12 --max-time 180 "${'$'}base/${'$'}file" -o "${'$'}WGCF_TMP/wgcf.candidate" || return 1
      actual="${'$'}(sha256sum "${'$'}WGCF_TMP/wgcf.candidate" | awk '{print ${'$'}1}')"
      [ "${'$'}actual" = "${'$'}expected" ] || return 1
      chmod 700 "${'$'}WGCF_TMP/wgcf.candidate"
      wdtt_wgcf_compatible "${'$'}WGCF_TMP/wgcf.candidate" || return 1
      WGCF_SELECTED_VERSION="${'$'}version"
      WGCF_SELECTED_SHA256="${'$'}actual"
      return 0
    }

    wdtt_fetch_wgcf_baseline() {
      local actual
      curl -fsSL --proto '=https' --proto-redir '=https' --max-filesize 67108864 --retry 2 --connect-timeout 12 --max-time 180 "${'$'}WGCF_BASELINE_URL" -o "${'$'}WGCF_TMP/wgcf.candidate" || return 1
      actual="${'$'}(sha256sum "${'$'}WGCF_TMP/wgcf.candidate" | awk '{print ${'$'}1}')"
      [ "${'$'}actual" = "${'$'}WGCF_BASELINE_SHA256" ] || return 1
      chmod 700 "${'$'}WGCF_TMP/wgcf.candidate"
      wdtt_wgcf_compatible "${'$'}WGCF_TMP/wgcf.candidate" || return 1
      WGCF_SELECTED_VERSION="${'$'}WGCF_BASELINE_VERSION"
      WGCF_SELECTED_SHA256="${'$'}actual"
      return 0
    }

    wdtt_install_or_update_wgcf() {
      local arch latest_json latest_tag latest_version current_sha staged account probe_log
      umask 077
      arch="${'$'}(uname -m)"
      case "${'$'}arch" in
        x86_64|amd64) ;;
        *) echo WDTT_ERROR=warp_unsupported_arch; return 2;;
      esac
      command -v curl >/dev/null 2>&1 || { echo WDTT_ERROR=warp_download_tools_missing; return 2; }
      command -v sha256sum >/dev/null 2>&1 || { echo WDTT_ERROR=warp_checksum_tool_missing; return 2; }
      mkdir -p "${'$'}WGCF_STATE_DIR"
      chmod 700 "${'$'}WGCF_STATE_DIR"
      WGCF_TMP="${'$'}(mktemp -d "${'$'}WGCF_STATE_DIR/tool.XXXXXX")"
      WGCF_SELECTED_VERSION=""
      WGCF_SELECTED_SHA256=""
      latest_json="${'$'}WGCF_TMP/latest.json"
      latest_version=""
      if curl -fsSL --proto '=https' --proto-redir '=https' --max-filesize 1048576 --retry 1 --connect-timeout 10 --max-time 30 -H 'Accept: application/vnd.github+json' "${'$'}WGCF_LATEST_API" -o "${'$'}latest_json" 2>/dev/null &&
         grep -Eq '"draft"[[:space:]]*:[[:space:]]*false([,[:space:]]|})' "${'$'}latest_json" &&
         grep -Eq '"prerelease"[[:space:]]*:[[:space:]]*false([,[:space:]]|})' "${'$'}latest_json"; then
        latest_tag="${'$'}(sed -n 's/.*"tag_name"[[:space:]]*:[[:space:]]*"\(v[0-9][0-9.]*\)".*/\1/p' "${'$'}latest_json" | head -n 1)"
        latest_version="${'$'}{latest_tag#v}"
        printf '%s' "${'$'}latest_version" | grep -Eq '^[0-9]+\.[0-9]+\.[0-9]+${'$'}' || latest_version=""
      fi
      if [ -n "${'$'}latest_version" ]; then
        wdtt_fetch_wgcf_release "${'$'}latest_version" || true
      fi
      if [ -z "${'$'}WGCF_SELECTED_VERSION" ]; then
        if wdtt_wgcf_compatible "${'$'}WGCF_BIN"; then
          WGCF_SELECTED_VERSION="${'$'}(cat "${'$'}WGCF_STATE_DIR/wgcf-version" 2>/dev/null || echo установленная)"
          WGCF_SELECTED_SHA256="${'$'}(sha256sum "${'$'}WGCF_BIN" | awk '{print ${'$'}1}')"
          printf '%s\n' "${'$'}WGCF_SELECTED_VERSION" >"${'$'}WGCF_STATE_DIR/wgcf-version"
          printf '%s\n' "${'$'}WGCF_SELECTED_SHA256" >"${'$'}WGCF_STATE_DIR/wgcf-sha256"
          chmod 600 "${'$'}WGCF_STATE_DIR/wgcf-version" "${'$'}WGCF_STATE_DIR/wgcf-sha256"
          rm -rf "${'$'}WGCF_TMP"
          echo "Свежий выпуск wgcf сейчас не проверен; сохранена установленная совместимая версия ${'$'}WGCF_SELECTED_VERSION."
          return 0
        fi
        wdtt_fetch_wgcf_baseline || { rm -rf "${'$'}WGCF_TMP"; echo WDTT_ERROR=warp_wgcf_download_failed; return 2; }
      fi
      current_sha=""
      [ -x "${'$'}WGCF_BIN" ] && current_sha="${'$'}(sha256sum "${'$'}WGCF_BIN" | awk '{print ${'$'}1}')"
      if [ "${'$'}current_sha" != "${'$'}WGCF_SELECTED_SHA256" ]; then
        account="${'$'}WGCF_STATE_DIR/wgcf-account.toml"
        if [ -e "${'$'}account" ] || [ -L "${'$'}account" ]; then
          [ -f "${'$'}account" ] && [ ! -L "${'$'}account" ] || {
            rm -rf "${'$'}WGCF_TMP"; echo WDTT_ERROR=warp_account_invalid; return 2;
          }
          probe_log="${'$'}WGCF_TMP/account-check.log"
          # generate uses the saved registration read-only and tests the actual profile contract.
          if ! wdtt_wgcf_generate "${'$'}WGCF_TMP/wgcf.candidate" "${'$'}account" "${'$'}WGCF_TMP/account-check.conf" >"${'$'}probe_log" 2>&1 ||
             ! wdtt_wgcf_validate_profile "${'$'}WGCF_TMP/account-check.conf"; then
            echo WDTT_ERROR=warp_wgcf_update_check_failed
            echo "Новый wgcf не подтвердил генерацию профиля; установленный файл и регистрация сохранены."
            tail -n 8 "${'$'}probe_log" | wdtt_wg_sanitize_log
            rm -rf "${'$'}WGCF_TMP"
            return 2
          fi
        fi
        mkdir -p "${'$'}(dirname "${'$'}WGCF_BIN")"
        staged="${'$'}(mktemp "${'$'}WGCF_BIN.XXXXXX")" || { rm -rf "${'$'}WGCF_TMP"; return 2; }
        if ! install -m 700 "${'$'}WGCF_TMP/wgcf.candidate" "${'$'}staged" ||
           [ "${'$'}(sha256sum "${'$'}staged" | awk '{print ${'$'}1}')" != "${'$'}WGCF_SELECTED_SHA256" ] ||
           ! mv -f "${'$'}staged" "${'$'}WGCF_BIN"; then
          rm -f "${'$'}staged"; rm -rf "${'$'}WGCF_TMP"
          echo WDTT_ERROR=warp_wgcf_install_failed
          return 2
        fi
      fi
      printf '%s\n' "${'$'}WGCF_SELECTED_VERSION" >"${'$'}WGCF_STATE_DIR/wgcf-version"
      printf '%s\n' "${'$'}WGCF_SELECTED_SHA256" >"${'$'}WGCF_STATE_DIR/wgcf-sha256"
      chmod 600 "${'$'}WGCF_STATE_DIR/wgcf-version" "${'$'}WGCF_STATE_DIR/wgcf-sha256"
      rm -rf "${'$'}WGCF_TMP"
      echo "Версия wgcf: ${'$'}WGCF_SELECTED_VERSION; SHA-256 проверен."
    }
""".trimIndent()
