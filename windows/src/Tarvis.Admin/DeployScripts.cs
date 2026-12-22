using System.Text.RegularExpressions;

namespace Tarvis.Admin;

// Пути внедряются только внутренними тестами. Пользователь/IPC их не задают.
internal sealed record DeployPaths(string Backup = "/var/tmp/wdtt-plus-update-backup", string Config = "/etc/wdtt",
    string Binary = "/usr/local/bin/wdtt-server", string Unit = "/etc/systemd/system/wdtt.service",
    string Lock = "/run/lock/wdtt-plus-update.lock", string Ownership = "/var/lib/wdtt-server-installer/ownership",
    string OperationTool = "/var/lib/wdtt-server-installer/update-runtime/runtime");

internal static class DeployScripts
{
    internal static string VerifyResetPassword(string password, DeployPaths? paths = null, string? operationTool = null)
    {
        byte[] bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(password);
        string encoded;
        try { encoded = Convert.ToBase64String(bytes); }
        finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(bytes); }
        return Context(paths) + (operationTool == null ? "" : $"OPERATION_TOOL={Quote(operationTool)}\n") + """
            lock
            inspect >/dev/null
            case "$owner" in app|preserved) ;; *) exit 2 ;; esac
            [ "$pending" = none ] || exit 2
            if [ -x "$OPERATION_TOOL" ]; then
            "$OPERATION_TOOL" util verify-reset "$CONFIG/passwords.json" <<'WDTT_NATIVE_RESET'
            """ + $"\n{encoded}\nWDTT_NATIVE_RESET\n" + """
            else
            python3 - "$CONFIG/passwords.json" <<'WDTT_RESET_PASSWORD'
            import base64,hmac,json,os,stat,sys
            def unique(pairs):
                out={}
                for key,value in pairs:
                    if key in out: raise ValueError()
                    out[key]=value
                return out
            info=os.lstat(sys.argv[1])
            if not stat.S_ISREG(info.st_mode) or info.st_nlink!=1 or info.st_uid!=os.geteuid() or info.st_mode&0o077 or not 0<info.st_size<=5000000: raise ValueError()
            with open(sys.argv[1],'rb') as file: data=json.loads(file.read(5000001),object_pairs_hook=unique)
            """ + $"\nprovided=json.loads(base64.b64decode('{encoded}',validate=True))\n" + """
            valid=hmac.compare_digest(data['main_password'].encode('utf-8'),provided.encode('utf-8'))
            print('WDTT_DEPLOY_PASSWORD='+('ok' if valid else 'invalid'))
            WDTT_RESET_PASSWORD
            fi
            """ + "\n";
    }
    internal static string PromoteLegacyUnit() => """
        promoted=$(mktemp "${WDTT_SYSTEMD_UNIT_PATH}.promote.XXXXXX")
        { printf '# Managed by WDTT Plus Android deploy\n# WDTT deploy compatibility: 1\n'; cat "$WDTT_SYSTEMD_UNIT_PATH"; } > "$promoted"
        chmod 644 "$promoted"
        mv -f -- "$promoted" "$WDTT_SYSTEMD_UNIT_PATH"
        """ + "\n";
    internal static string RestoreSettings(string? database = "/etc/wdtt/passwords.json") =>
        "settings=$(if [ -x \"$OPERATION_TOOL\" ]; then \"$OPERATION_TOOL\" util saved-settings " + (database == null ? "\"$CONFIG/passwords.json\"" : Quote(database)) + "; else python3 - " + (database == null ? "\"$CONFIG/passwords.json\"" : Quote(database)) + " <<'WDTT_SAVED_SETTINGS'\n" + """
        import ipaddress,json,sys
        def unique(pairs):
            result={}
            for key,value in pairs:
                if key in result: raise ValueError('duplicate field')
                result[key]=value
            return result
        with open(sys.argv[1]) as file: data=json.load(file,object_pairs_hook=unique)
        ports=str(data['default_ports']).split(',')
        if len(ports)!=3 or any(not p.isdecimal() or not 1<=int(p)<=65535 for p in ports) or ports[0]==ports[1]: raise ValueError('invalid saved ports')
        dns=str(data['dns']).split(',')
        if not 1<=len(dns)<=4: raise ValueError('invalid saved DNS')
        for value in dns: ipaddress.ip_address(value)
        limit=data.get('max_passwords',50)
        if type(limit)!=int or not 1<=limit<=1000000: raise ValueError('invalid saved limit')
        print(int(ports[0]),int(ports[1]),limit,','.join(dns))
        WDTT_SAVED_SETTINGS
        fi
        ) || { echo 'Не удалось проверить сохранённые порты и DNS; восстановление не запущено.' >&2; exit 2; }
        read -r WDTT_DTLS_PORT WDTT_WG_PORT WDTT_MAX_PASSWORDS WDTT_DNS <<< "$settings"
        export WDTT_DTLS_PORT WDTT_WG_PORT WDTT_MAX_PASSWORDS WDTT_DNS
        """ + "\n";
    internal static string Quote(string value) => "'" + value.Replace("'", "'\"'\"'") + "'";
    internal static string Context(DeployPaths? paths = null)
    {
        var p = paths ?? new();
        string manualTransaction = p.Ownership[..p.Ownership.LastIndexOf('/')] + "/transaction";
        return $"PRODUCTION={(paths == null ? 1 : 0)}\nTARGET_VERSION={DeployContract.ServerVersion}\nBACKUP={Quote(p.Backup)}\nCONFIG={Quote(p.Config)}\nBINARY={Quote(p.Binary)}\nUNIT={Quote(p.Unit)}\nLOCK={Quote(p.Lock)}\nOWNERSHIP={Quote(p.Ownership)}\nOPERATION_TOOL={Quote(p.OperationTool)}\nMANUAL_TRANSACTION={Quote(manualTransaction)}\n" + """
            set -euo pipefail
            umask 077
            regular() { [ -f "$1" ] && [ ! -L "$1" ] && [ "$(stat -c %h "$1")" = 1 ]; }
            tree() {
              [ -d "$1" ] && [ ! -L "$1" ] || return 1
              local bad
              bad=$(find "$1" -mindepth 1 \( -type l -o ! \( -type f -o -type d \) -o \( -type f -links +1 \) \) -print -quit) || return 1
              [ -z "$bad" ]
            }
            lock() {
              [ ! -L "$LOCK" ] || exit 2
              if [ ! -e "$LOCK" ]; then (set -C; : > "$LOCK") 2>/dev/null || true; fi
              regular "$LOCK" && [ "$(stat -c %u "$LOCK")" = "$(id -u)" ] || exit 2
              exec 9<"$LOCK"
              flock -n 9 || exit 2
            }
            phase() { printf '%s\n' "$1" > "$BACKUP/state.next"; mv -f -- "$BACKUP/state.next" "$BACKUP/state"; sync -f "$BACKUP"; }
            fresh_input_rules() {
              local pair protocol port status
              command -v iptables >/dev/null || return 0
              for pair in "udp $1" "udp $2"; do
                read -r protocol port <<< "$pair"
                status=0; iptables -w 5 -C INPUT -p "$protocol" --dport "$port" -m comment --comment WDTT_MANAGED -j ACCEPT >/dev/null 2>&1 || status=$?
                case "$status" in 0) status=present ;; 1) status=absent ;; *) return 2 ;; esac
                printf '# WDTT Windows fresh INPUT rule: %s %s %s\n' "$protocol" "$port" "$status"
              done
            }
            rollback_fresh_input() {
              # Владение правилами записано в новом unit, формат общей копии прежний.
              # Only a new service or this exact replacement attempt owns new rules.
              regular "$UNIT" || return 0
              if [ -f "$BACKUP/had_service" ]; then
                grep -Fqx "# WDTT Windows replacement installation: $(cat "$BACKUP/attempt")" "$UNIT" || return 0
              fi
              local rules protocol port status extra count=0
              rules=$(sed -n 's/^# WDTT Windows fresh INPUT rule: //p' "$UNIT") || return 3
              [ -n "$rules" ] || return 0
              grep -Fqx '# Managed by WDTT Plus Android deploy' "$UNIT" && grep -Fqx '# WDTT deploy compatibility: 1' "$UNIT" || return 3
              # Проверяем все записи до удаления. Текст unit не исполняется.
              while read -r protocol port status extra; do
                [ -z "$extra" ] && [[ "$protocol" =~ ^(tcp|udp)$ ]] && [[ "$port" =~ ^[1-9][0-9]{0,4}$ ]] && [ "$port" -le 65535 ] && [[ "$status" =~ ^(present|absent)$ ]] || return 3
                count=$((count + 1))
              done <<< "$rules"
              { [ "$count" = 2 ] || [ "$count" = 3 ]; } && command -v iptables >/dev/null || return 3
              while read -r protocol port status; do
                [ "$protocol" = udp ] || continue # Keep historical SSH permits; never cut off the recovery connection.
                [ "$status" = absent ] || continue
                extra=0; iptables -w 5 -C INPUT -p "$protocol" --dport "$port" -m comment --comment WDTT_MANAGED -j ACCEPT >/dev/null 2>&1 || extra=$?
                case "$extra" in
                  0) iptables -w 5 -D INPUT -p "$protocol" --dport "$port" -m comment --comment WDTT_MANAGED -j ACCEPT || return 3 ;;
                  1) : ;; # Уже удалено предыдущей прерванной попыткой отката.
                  *) return 3 ;;
                esac
              done <<< "$rules"
            }
            manifest() {
              (cd "$BACKUP"; find . -mindepth 1 -type f ! -path ./state ! -path ./state.next ! -path ./checksums ! -path ./failure -print0 | LC_ALL=C sort -z | xargs -0 -r sha256sum --)
            }
            backup_valid() {
              tree "$BACKUP" && [ "$(stat -c %a "$BACKUP")" = 700 ] && [ "$(stat -c %u "$BACKUP")" = "$(id -u)" ] || return 1
              regular "$BACKUP/format" && [ "$(cat "$BACKUP/format")" = 2 ] && regular "$BACKUP/state" && regular "$BACKUP/attempt" && regular "$BACKUP/checksums" || return 1
              case "$(cat "$BACKUP/state")" in prepared|applying|rolling_back|committed) ;; *) return 1 ;; esac
              local unknown marker path
              unknown=$(find "$BACKUP" -mindepth 1 -maxdepth 1 ! -name state ! -name state.next ! -name format ! -name attempt ! -name checksums ! -name failure ! -name config ! -name wdtt-server ! -name wdtt.service ! -name had_config ! -name had_binary ! -name had_service ! -name was_active ! -name was_enabled -print -quit)
              [ -z "$unknown" ] || return 1
              for marker in had_config had_binary had_service was_active was_enabled; do
                [ ! -e "$BACKUP/$marker" ] || regular "$BACKUP/$marker" || return 1
              done
              for marker in config binary service; do
                case "$marker" in config) path=config ;; binary) path=wdtt-server ;; service) path=wdtt.service ;; esac
                if [ -f "$BACKUP/had_$marker" ]; then
                  if [ "$marker" = config ]; then tree "$BACKUP/$path" || return 1; else regular "$BACKUP/$path" || return 1; fi
                else [ ! -e "$BACKUP/$path" ] || return 1; fi
              done
              if [ -f "$BACKUP/was_active" ] || [ -f "$BACKUP/was_enabled" ]; then [ -f "$BACKUP/had_service" ] || return 1; fi
              [ "$(cat "$BACKUP/checksums")" = "$(manifest)" ]
            }
            inspect() {
              if [ "$PRODUCTION" = 1 ]; then [ "$(uname -s)" = Linux ] && [ "$(uname -m)" = x86_64 ] || return 2; fi
              owner=unknown; binary_hash=none; unit_hash=none; version=unknown; pending=none
              for path in "$BINARY" "$UNIT" "$OWNERSHIP"; do
                [ ! -e "$path" ] && [ ! -L "$path" ] || regular "$path" || return 2
              done
              [ ! -e "$CONFIG" ] && [ ! -L "$CONFIG" ] || tree "$CONFIG" || return 2
              if [ -e "$OWNERSHIP" ] || [ -L "$OWNERSHIP" ] || [ -e "$MANUAL_TRANSACTION" ] || [ -L "$MANUAL_TRANSACTION" ] ||
                { regular "$UNIT" && grep -Fqx '# Managed by WDTT Plus standalone server installer' "$UNIT"; }; then owner=standalone
              elif [ ! -e "$BINARY" ] && [ ! -e "$UNIT" ] && [ ! -e "$CONFIG" ]; then owner=empty
              elif regular "$UNIT" && regular "$BINARY" && [ -x "$BINARY" ] && tree "$CONFIG" &&
                regular "$CONFIG/passwords.json" && [ -s "$CONFIG/passwords.json" ] &&
                regular "$CONFIG/wg-keys.dat" && [ -s "$CONFIG/wg-keys.dat" ] &&
                grep -Eq '^ExecStart=/usr/local/bin/wdtt-server([[:space:]]|$)' "$UNIT" &&
                grep -Eq '(^|[[:space:]])-config-dir[[:space:]]+/etc/wdtt([[:space:]]|$)' "$UNIT"; then
                if grep -Fqx '# Managed by WDTT Plus Android deploy' "$UNIT"; then
                  if grep -Fqx '# WDTT deploy compatibility: 1' "$UNIT"; then owner=app; fi
                elif ! grep -q '^# WDTT deploy compatibility:' "$UNIT" && grep -Fq wdtt0 "$UNIT"; then owner=legacy; fi
              elif [ ! -e "$BINARY" ] && [ ! -L "$BINARY" ] && [ ! -e "$UNIT" ] && [ ! -L "$UNIT" ] && tree "$CONFIG" &&
                regular "$CONFIG/passwords.json" && [ -s "$CONFIG/passwords.json" ] &&
                regular "$CONFIG/wg-keys.dat" && [ -s "$CONFIG/wg-keys.dat" ] &&
                [ "$(stat -c %a "$CONFIG")" = 700 ] && [ "$(stat -c %u "$CONFIG")" = "$(id -u)" ] &&
                [ "$(stat -c %a "$CONFIG/passwords.json")" = 600 ] && [ "$(stat -c %a "$CONFIG/wg-keys.dat")" = 600 ]; then
                if { regular "$CONFIG/.android-deploy-preserved" &&
                     [ "$(cat "$CONFIG/.android-deploy-preserved")" = 'Preserved by WDTT Plus Android deploy' ]; } ||
                   { [ ! -e "$CONFIG/.android-deploy-preserved" ] && [ ! -L "$CONFIG/.android-deploy-preserved" ] &&
                     [ -z "$(find "$CONFIG" -mindepth 1 -maxdepth 1 ! -name passwords.json ! -name wg-keys.dat -print -quit)" ]; }; then owner=preserved; fi
              fi
              if [ "$PRODUCTION" = 1 ]; then
                fragment=$(systemctl show -p FragmentPath --value wdtt)
                if { [ "$owner" = app ] || [ "$owner" = legacy ]; } && [ "$fragment" != "$UNIT" ]; then owner=unknown; fi
                if [ "$owner" = empty ] || [ "$owner" = preserved ]; then
                  if [ -n "$fragment" ] || [ "$(systemctl show -p LoadState --value wdtt)" != not-found ] || ip link show wdtt0 >/dev/null 2>&1; then owner=unknown; fi
                fi
              fi
              if regular "$BINARY"; then binary_hash=$(sha256sum "$BINARY" | cut -d ' ' -f1); fi
              if regular "$UNIT"; then unit_hash=$(sha256sum "$UNIT" | cut -d ' ' -f1); fi
              # Never execute an unknown/foreign binary during inspection.
              if [ "$owner" = app ] || [ "$owner" = legacy ]; then version=$(timeout 10 "$BINARY" --version 2>/dev/null) || version=unknown; [[ "$version" =~ ^[0-9]{1,6}$ ]] || version=unknown; fi
              active=0; enabled=0
              if systemctl is-active --quiet wdtt; then active=1; fi
              if systemctl is-enabled --quiet wdtt; then enabled=1; fi
              if [ -e "$BACKUP" ] || [ -L "$BACKUP" ]; then
                pending=invalid
                if backup_valid; then pending=$(cat "$BACKUP/state");
                elif tree "$BACKUP" && regular "$BACKUP/state" && regular "$BACKUP/format" && [ "$(cat "$BACKUP/format")" = 2 ]; then
                  case "$(cat "$BACKUP/state")" in preparing|preparation_failed) pending=preparation_incomplete ;; esac
                fi
              fi
              fingerprint=$(printf '%s\n' "$owner" "$binary_hash" "$unit_hash" "$active" "$enabled" | sha256sum | cut -d ' ' -f1)
              printf 'WDTT_DEPLOY_V1|%s|%s|%s|%s|%s|%s|%s|%s\n' "$owner" "$version" "$binary_hash" "$unit_hash" "$active" "$enabled" "$pending" "$fingerprint"
            }
            stop_owned() { systemctl stop wdtt || { [ "$(systemctl show -p LoadState --value wdtt)" = not-found ] && ! pgrep -x wdtt-server >/dev/null; }; ! systemctl is-active --quiet wdtt; }
            cleanup_network() {
              [ -e "$CONFIG/.network-state.json" ] || [ -L "$CONFIG/.network-state.json" ] || return 0
              regular "$BINARY" && [ -x "$BINARY" ] || return 3
              "$BINARY" -config-dir "$CONFIG" -network-cleanup >/dev/null || return 3
            }
            rollback() {
              backup_valid || return 2
              [ "$(cat "$BACKUP/state")" != committed ] || return 2
              [ ! -e "$OWNERSHIP" ] && [ ! -L "$OWNERSHIP" ] && [ ! -e "$MANUAL_TRANSACTION" ] && [ ! -L "$MANUAL_TRANSACTION" ] || return 2
              if regular "$UNIT" && grep -Fqx '# Managed by WDTT Plus standalone server installer' "$UNIT"; then return 2; fi
              [ ! -L "$CONFIG" ] && [ ! -L "$BINARY" ] && [ ! -L "$UNIT" ] || return 2
              if [ ! -f "$BACKUP/had_service" ] && [ -e "$UNIT" ]; then
                regular "$UNIT" && grep -Fqx '# Managed by WDTT Plus Android deploy' "$UNIT" && grep -Fqx '# WDTT deploy compatibility: 1' "$UNIT" || return 2
              fi
              wdtt_mount_safety || return 2
              phase rolling_back || return 3
              stop_owned || return 3
              cleanup_network || return 3
              rollback_fresh_input || return 3
              if [ ! -f "$BACKUP/was_enabled" ] && [ -e "$UNIT" ]; then systemctl disable wdtt >/dev/null 2>&1 || return 3; fi
              if [ -f "$BACKUP/had_binary" ]; then
                replacement=$(mktemp "${BINARY}.restore.XXXXXX") || return 3
                install -m 755 "$BACKUP/wdtt-server" "$replacement" || return 3
                cmp -s "$BACKUP/wdtt-server" "$replacement" || return 3
                mv -f -- "$replacement" "$BINARY" || return 3
              else rm -f -- "$BINARY" || return 3; fi
              if [ -f "$BACKUP/had_service" ]; then
                replacement=$(mktemp "${UNIT}.restore.XXXXXX") || return 3
                install -m 644 "$BACKUP/wdtt.service" "$replacement" || return 3
                cmp -s "$BACKUP/wdtt.service" "$replacement" || return 3
                mv -f -- "$replacement" "$UNIT" || return 3
              else rm -f -- "$UNIT" || return 3; fi
              rm -rf -- "$CONFIG" || return 3
              if [ -f "$BACKUP/had_config" ]; then cp -a -- "$BACKUP/config" "$CONFIG" && diff -qr "$BACKUP/config" "$CONFIG" >/dev/null || return 3; fi
              for path in "$BINARY" "$UNIT" "$CONFIG"; do [ ! -e "$path" ] || sync -f "$path" || return 3; done
              systemctl daemon-reload || return 3
              if [ -f "$BACKUP/was_enabled" ]; then systemctl enable wdtt >/dev/null 2>&1 || return 3
              elif [ -f "$BACKUP/had_service" ]; then systemctl disable wdtt >/dev/null 2>&1 || return 3; fi
              if [ -f "$BACKUP/was_active" ]; then systemctl start wdtt && systemctl is-active --quiet wdtt || return 3
              else ! systemctl is-active --quiet wdtt || return 3; fi
              archive=$(mktemp -d "${BACKUP}.rolled-back.XXXXXX") || return 3
              mv -T -- "$BACKUP" "$archive/copy" || return 3
              sync -f "$(dirname "$BACKUP")" || return 3
              echo WDTT_DEPLOY_ROLLBACK=ok
            }
            """ + "\nwdtt_mount_safety() {\n" + RestoreScripts.MountSafety + "\n}\n";
    }
    internal static string InspectionPrerequisites(string prefix) => $$"""
        if [ "$PRODUCTION" = 1 ] && { [ "$(uname -s)" != Linux ] || [ "$(uname -m)" != x86_64 ]; }; then
          echo {{prefix}}=platform; exit 0
        fi
        if [ -f "$BINARY" ] && [ ! -L "$BINARY" ]; then
          links=$(stat -c %h "$BINARY")
          if [ "$links" -gt 1 ]; then echo {{prefix}}=binary_links; exit 0; fi
        fi
        """ + "\n";
    internal static string Inspect(DeployPaths? paths = null) => Context(paths) + InspectionPrerequisites("WDTT_DEPLOY_BLOCKED") + "if ! wdtt_mount_safety 2>/dev/null; then echo WDTT_DEPLOY_BLOCKED=mount; exit 0; fi\ninspect\n";
    internal static string Commit(string attempt, string fingerprint, DeployPaths? paths = null)
    {
        if (!Guid.TryParseExact(attempt, "D", out _) || !Regex.IsMatch(fingerprint, @"\A[0-9a-f]{64}\z")) throw new ArgumentException();
        return Context(paths) + $"lock\ninspect >/dev/null\n[ \"$owner\" = app ] && [ \"$version\" = {DeployContract.ServerVersion} ] && [ \"$fingerprint\" = {Quote(fingerprint)} ] && [ \"$pending\" = applying ] || exit 2\nbackup_valid && [ \"$(cat \"$BACKUP/attempt\")\" = {Quote(attempt)} ] || exit 2\nphase committed\necho WDTT_DEPLOY_COMMIT=ok\n";
    }
    internal static string KeepCurrent(string attempt, string fingerprint, DeployPaths? paths = null)
    {
        if (!Guid.TryParseExact(attempt, "D", out _) || !Regex.IsMatch(fingerprint, @"\A[0-9a-f]{64}\z")) throw new ArgumentException();
        return Context(paths) + $"lock\ninspect >/dev/null\n[ \"$owner\" = app ] && [ \"$version\" = {DeployContract.ServerVersion} ] && [ \"$active\" = 1 ] && [ \"$fingerprint\" = {Quote(fingerprint)} ] || exit 2\n" +
            $"backup_valid && [ \"$(cat \"$BACKUP/attempt\")\" = {Quote(attempt)} ] || exit 2\n" +
            "case \"$pending\" in prepared|applying|rolling_back) ;; *) exit 2 ;; esac\nphase committed\necho WDTT_DEPLOY_KEEP=ok\n";
    }
    internal static string ArchiveLegacyPreparation(string fingerprint, DeployPaths? paths = null)
    {
        if (!Regex.IsMatch(fingerprint, @"\A[0-9a-f]{64}\z")) throw new ArgumentException();
        return Context(paths) + $"lock\ninspect >/dev/null\n[ \"$owner\" = app ] && [ \"$version\" = {DeployContract.ServerVersion} ] && [ \"$active\" = 1 ] && [ \"$fingerprint\" = {Quote(fingerprint)} ] || exit 2\n" + """
            tree "$BACKUP" && tree "$BACKUP/config" && [ "$(stat -c %a "$BACKUP")" = 700 ] &&
              [ "$(stat -c %u "$BACKUP")" = "$(id -u)" ] || exit 2
            [ ! -e "$BACKUP/state" ] && [ ! -L "$BACKUP/state" ] || exit 2
            [ -z "$(find "$BACKUP" -mindepth 1 -maxdepth 1 ! -name config -print -quit)" ] || exit 2
            archive=$(mktemp -d "${BACKUP}.incomplete.XXXXXX")
            mv -T -- "$BACKUP" "$archive/copy"; sync -f "$(dirname "$BACKUP")"
            echo WDTT_DEPLOY_ARCHIVE=ok
            """ + "\n";
    }
    internal static string Recovery(string attempt, bool finalize, DeployPaths? paths = null, string? fingerprint = null)
    {
        if (!Guid.TryParseExact(attempt, "D", out _) || fingerprint != null && (!finalize || !Regex.IsMatch(fingerprint, @"\A[0-9a-f]{64}\z"))) throw new ArgumentException();
        // A lost archive reply is successful only with this operation's intact
        // committed copy and the exact installation verified before commit.
        string completed = fingerprint == null ? "" : $"inspect >/dev/null\n[ \"$owner\" = app ] && [ \"$version\" = {DeployContract.ServerVersion} ] && [ \"$fingerprint\" = {Quote(fingerprint)} ] || exit 2\n" + """
            if [ "$pending" = none ]; then
              original_backup=$BACKUP; matches=0
              while IFS= read -r -d '' archive; do
                BACKUP="$archive/copy"
                if backup_valid && [ "$(cat "$BACKUP/state")" = committed ] &&
            """ + $"\n[ \"$(cat \"$BACKUP/attempt\")\" = {Quote(attempt)} ]; then matches=$((matches + 1)); fi\n" + """
              done < <(find "$(dirname "$original_backup")" -mindepth 1 -maxdepth 1 -type d -name "$(basename "$original_backup").completed.??????" -print0)
              BACKUP=$original_backup
              [ "$matches" = 1 ] || exit 2
              echo WDTT_DEPLOY_FINALIZE=ok
              exit 0
            fi
            """ + "\n";
        return Context(paths) + $"lock\n[ ! -e \"$OWNERSHIP\" ] && [ ! -L \"$OWNERSHIP\" ] || exit 2\n[ ! -e \"$MANUAL_TRANSACTION\" ] && [ ! -L \"$MANUAL_TRANSACTION\" ] || exit 2\nif regular \"$UNIT\" && grep -Fqx '# Managed by WDTT Plus standalone server installer' \"$UNIT\"; then exit 2; fi\n" + completed + $"regular \"$BACKUP/attempt\" && [ \"$(cat \"$BACKUP/attempt\")\" = {Quote(attempt)} ] || exit 2\n" + (finalize ? """
            backup_valid && [ "$(cat "$BACKUP/state")" = committed ] || exit 2
            if [ -f "$BACKUP/was_active" ] || [ ! -f "$BACKUP/had_service" ]; then systemctl is-active --quiet wdtt || exit 3
            else ! systemctl is-active --quiet wdtt || exit 3; fi
            archive=$(mktemp -d "${BACKUP}.completed.XXXXXX")
            mv -T -- "$BACKUP" "$archive/copy"; sync -f "$(dirname "$BACKUP")"
            echo WDTT_DEPLOY_FINALIZE=ok
            """ : """
            if backup_valid; then rollback; else
              tree "$BACKUP" && regular "$BACKUP/format" && [ "$(cat "$BACKUP/format")" = 2 ] && regular "$BACKUP/state" || exit 2
              [ "$(stat -c %a "$BACKUP")" = 700 ] && [ "$(stat -c %u "$BACKUP")" = "$(id -u)" ] || exit 2
              case "$(cat "$BACKUP/state")" in preparing|preparation_failed) ;; *) exit 2 ;; esac
              inspect >/dev/null
              case "$owner" in app|legacy|preserved) ;; empty) [ ! -e "$BACKUP/was_active" ] && [ ! -e "$BACKUP/was_enabled" ] || exit 3 ;; *) exit 3 ;; esac
              [ ! -e "$BACKUP/was_active" ] || regular "$BACKUP/was_active" || exit 2
              if [ -f "$BACKUP/was_active" ]; then systemctl start wdtt; systemctl is-active --quiet wdtt || exit 3; fi
              archive=$(mktemp -d "${BACKUP}.incomplete.XXXXXX"); mv -T -- "$BACKUP" "$archive/copy"; sync -f "$(dirname "$BACKUP")"
              echo WDTT_DEPLOY_ROLLBACK=ok
            fi
            """);
    }
    internal static string PrepareTransaction() => """
            mkdir -m 700 "$BACKUP"
            printf '2\n' > "$BACKUP/format"; printf '%s\n' "$ATTEMPT" > "$BACKUP/attempt"
            phase preparing
            if [ "$active" = 1 ]; then touch "$BACKUP/was_active"; fi
            if [ "$enabled" = 1 ]; then touch "$BACKUP/was_enabled"; fi
            on_exit() {
              status=$?; trap - EXIT HUP INT TERM
              if [ "$status" != 0 ]; then
                set +e
                if backup_valid; then rollback || echo WDTT_DEPLOY_ROLLBACK=failed
                else
                  phase preparation_failed
                  if [ -f "$BACKUP/was_active" ]; then systemctl start wdtt; fi
                  echo WDTT_DEPLOY_PREPARATION=incomplete
                fi
              fi
              exit "$status"
            }
            trap on_exit EXIT
            trap 'exit 129' HUP; trap 'exit 130' INT; trap 'exit 143' TERM
            stop_owned
            cleanup_network
            if [ -d "$CONFIG" ]; then cp -a -- "$CONFIG" "$BACKUP/config"; diff -qr "$CONFIG" "$BACKUP/config" >/dev/null; touch "$BACKUP/had_config"; fi
            if regular "$BINARY"; then cp -a "$BINARY" "$BACKUP/wdtt-server"; cmp -s "$BINARY" "$BACKUP/wdtt-server"; touch "$BACKUP/had_binary"; fi
            if regular "$UNIT"; then cp -a "$UNIT" "$BACKUP/wdtt.service"; cmp -s "$UNIT" "$BACKUP/wdtt.service"; touch "$BACKUP/had_service"; fi
            manifest > "$BACKUP/checksums"; phase prepared
            backup_valid
            phase applying
            """ + "\n";
    internal static string Apply(string attempt, string stage, string expected, string binaryHash, bool fresh, DeployPaths? paths = null, string? installForTests = null, int dtls = 56000, int wg = 56001, int ssh = 22, bool reportProgress = false, bool reinstall = false, bool botSettings = false)
    {
        if (!Guid.TryParseExact(attempt, "D", out _) || !Regex.IsMatch(stage, @"\A/var/tmp/wdtt-plus-deploy-[0-9a-f]{32}\z") && paths == null ||
            !Regex.IsMatch(expected, @"\A[0-9a-f]{64}\z") || !Regex.IsMatch(binaryHash, @"\A[0-9a-f]{64}\z") || dtls is < 1 or > 65535 || wg is < 1 or > 65535 || ssh is < 1 or > 65535 || fresh && reinstall) throw new ArgumentException();
        string header = Context(paths) + $"ATTEMPT={Quote(attempt)}\nSTAGE={Quote(stage)}\nEXPECTED={Quote(expected)}\nNEW_HASH={Quote(binaryHash)}\nDTLS={dtls}\nWG={wg}\nSSH={ssh}\nFRESH={(fresh ? 1 : 0)}\nREINSTALL={(reinstall ? 1 : 0)}\n";
        string script = header + """
            lock
            if [ "$PRODUCTION" = 1 ]; then [ "$(id -u)" = 0 ] || exit 2; fi
            inspect >/dev/null
            [ "$fingerprint" = "$EXPECTED" ] && [ "$pending" = none ] || exit 2
            if [ "$FRESH" = 1 ]; then [ "$owner" = empty ]; else
              case "$owner" in app|legacy|preserved) ;; *) exit 2 ;; esac
            fi
            previous_owner=$owner
            if [ "$REINSTALL" = 1 ]; then
              case "$owner" in app|preserved) ;; *) exit 2 ;; esac
            fi
            restoring=0; if [ "$owner" = preserved ]; then restoring=1; fi
            if [ "$FRESH" != 1 ] && [ "$restoring" != 1 ]; then
              [[ "$version" =~ ^[0-9]{1,6}$ ]] && [ "$version" -gt 0 ] && [ "$version" -le "$TARGET_VERSION" ] || exit 2
            fi
            """ + "\nif [ \"$restoring\" = 1 ] && [ \"$REINSTALL\" != 1 ]; then\n" + RestoreSettings(null) + "DTLS=$WDTT_DTLS_PORT; WG=$WDTT_WG_PORT\nfi\n" + """
            wdtt_mount_safety
            fresh_preflight() {
              [ "$PRODUCTION" = 1 ] || return 0
              command -v ss >/dev/null && { command -v iptables >/dev/null || command -v nft >/dev/null; } || exit 2
              # A stopped owned daemon must release its interface. Do not let
              # canonical startup delete an unproven interface with the same name.
              if ip link show wdtt0 >/dev/null 2>&1; then exit 2; fi
              FRESH_INPUT_RULES=$(fresh_input_rules "$DTLS" "$WG" "$SSH") || exit 2
              [ -z "$(ss -H -lun "sport = :$DTLS")" ] && [ -z "$(ss -H -lun "sport = :$WG")" ] || exit 2
              # Any non-default IPv4 route overlapping the fixed WDTT subnet is foreign.
              ip -4 route show table all | awk '
                function address(s, a, n) { n=split(s,a,"."); if(n!=4)return -1; return ((a[1]*256+a[2])*256+a[3])*256+a[4] }
                BEGIN { target=((10*256+66)*256+66)*256; conflict=0 }
                { n=split($1,p,"/"); bits=(n==2?p[2]:32); ip=address(p[1]);
                  if(ip>=0 && bits>0 && bits<=32) { size=2^(32-bits); first=int(ip/size)*size; if(first<=target+255 && first+size-1>=target) conflict=1 } }
                END { exit conflict }' || exit 2
            }
            if { [ "$FRESH" = 1 ] || [ "$restoring" = 1 ]; } && [ "$REINSTALL" != 1 ]; then fresh_preflight; fi
            tree "$STAGE" && [ "$(stat -c %a "$STAGE")" = 700 ] && [ "$(stat -c %u "$STAGE")" = "$(id -u)" ] || exit 2
            regular "$STAGE/server" && [ "$(sha256sum "$STAGE/server" | cut -d ' ' -f1)" = "$NEW_HASH" ] || exit 2
            chmod 755 "$STAGE/server"
            [ "$(timeout 10 "$STAGE/server" --version)" = "$TARGET_VERSION" ] || exit 2
            for tool in cp cmp diff sha256sum find sort xargs stat mktemp du df awk flock install sync; do command -v "$tool" >/dev/null || exit 2; done
            required=32768
            for path in "$CONFIG" "$BINARY" "$UNIT"; do if [ -e "$path" ]; then required=$((required + $(du -sk "$path" | awk '{print $1}'))); fi; done
            available=$(df -Pk "$(dirname "$BACKUP")" | awk 'NR==2 {print $4}')
            [ "$available" -ge "$required" ] || exit 2
            """ + "\n" + PrepareTransaction() + """

            if [ "$REINSTALL" = 1 ]; then
              # The owned service is stopped and the entire copy is validated.
              # Recheck ports/routes now, so its previous listeners are not foreign.
              fresh_preflight
              backup_valid && [ "$(cat "$BACKUP/attempt")" = "$ATTEMPT" ]
              tree "$CONFIG" && regular "$CONFIG/passwords.json" && regular "$CONFIG/wg-keys.dat"
              rm -rf -- "$CONFIG"
              rm -f -- "$BINARY" "$UNIT"
            fi
            """ + "\n" + (installForTests ?? "bash \"$STAGE/install.sh\" >/dev/null 2>&1\n") + """
            # Снимок владения записан до первого запуска unit. При прерывании
            # подготовки unit ещё не добавлял INPUT-правила. Формат копии прежний.
            if { [ "$FRESH" = 1 ] || [ "$restoring" = 1 ] || [ "$REINSTALL" = 1 ]; } && [ "$PRODUCTION" = 1 ]; then
              regular "$UNIT" || exit 2
              printf '%s\n' "$FRESH_INPUT_RULES" >> "$UNIT"
              if [ "$REINSTALL" = 1 ]; then printf '# WDTT Windows replacement installation: %s\n' "$ATTEMPT" >> "$UNIT"; fi
            fi
            [ "$(sha256sum "$BINARY" | cut -d ' ' -f1)" = "$NEW_HASH" ] && [ "$(timeout 10 "$BINARY" --version)" = "$TARGET_VERSION" ]
            # Настройки, ключи, outbound-профиль и весь старый config сохраняются.
            # Проверка выполняется до запуска, пока сервер не обновляет счётчики.
            if [ -f "$BACKUP/had_service" ] && [ "$REINSTALL" != 1 ]; then
              if regular "$STAGE/expected-unit"; then cmp -s "$STAGE/expected-unit" "$UNIT"
              elif [ "$PRODUCTION" != 1 ]; then cmp -s "$BACKUP/wdtt.service" "$UNIT"
              else exit 3; fi
            fi
            """ + "\n" + (botSettings ? DeployBotScripts.ApplyAndVerify() : "if [ -f \"$BACKUP/had_config\" ] && [ \"$REINSTALL\" != 1 ]; then diff -qr \"$BACKUP/config\" \"$CONFIG\" >/dev/null; fi\n") + """
            for path in "$BINARY" "$UNIT" "$CONFIG"; do [ ! -e "$path" ] || sync -f "$path"; done
            systemctl daemon-reload
            # Canonical service creation enables it; retain the previous choice on reset.
            if [ "$REINSTALL" = 1 ] && [ "$restoring" != 1 ] && [ "$enabled" != 1 ]; then systemctl disable wdtt >/dev/null 2>&1; fi
            if [ "$FRESH" = 1 ] || [ "$restoring" = 1 ]; then systemctl enable wdtt >/dev/null 2>&1; fi
            if [ "$active" = 1 ] || [ "$FRESH" = 1 ] || [ "$restoring" = 1 ] || [ "$REINSTALL" = 1 ]; then systemctl start wdtt; systemctl is-active --quiet wdtt; fi
            if [ "$REINSTALL" = 1 ] && [ "$active" != 1 ] && [ "$restoring" != 1 ]; then
              # A new empty installation needs its own keys, even when the owner
              # had stopped the old service. Briefly initialize it, then keep it stopped.
              if [ "$PRODUCTION" = 1 ]; then
                deadline=$((SECONDS + 30))
                until regular "$CONFIG/wg-keys.dat" && [ -s "$CONFIG/wg-keys.dat" ] && [ -S /run/wdtt/admin.sock ]; do
                  systemctl is-active --quiet wdtt && [ "$SECONDS" -lt "$deadline" ] || exit 3
                  sleep 0.25
                done
              fi
              stop_owned
            fi
            trap - EXIT HUP INT TERM
            echo WDTT_DEPLOY_APPLY=ok
            printf 'WDTT_DEPLOY_UNIT_SHA256=%s\n' "$(sha256sum "$UNIT" | cut -d ' ' -f1)"
            """;
        if (reportProgress)
            script = script.Replace("stop_owned\n", "echo 'WDTT_DEPLOY_PROGRESS_V1|safety'\nstop_owned\n", StringComparison.Ordinal)
                .Replace("phase applying\n", "phase applying\necho 'WDTT_DEPLOY_PROGRESS_V1|install'\n", StringComparison.Ordinal)
                .Replace("systemctl daemon-reload\n", "echo 'WDTT_DEPLOY_PROGRESS_V1|start'\nsystemctl daemon-reload\n", StringComparison.Ordinal);
        return script;
    }
}
