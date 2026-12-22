using System.Text.RegularExpressions;
using System.Security.Cryptography;
using System.Text.Json;

namespace Tarvis.Admin;

internal static class RestoreScripts
{
    internal static string ReadStopped(AdminOperation operation, string mainPassword, DeployPaths? paths = null)
    {
        if (!operation.StoppedRead || operation.Mutating || operation.Name is not ("list" or "backup-export")) throw new ArgumentException();
        byte[] request = JsonSerializer.SerializeToUtf8Bytes(new { main_password = mainPassword, args = operation.Arguments });
        string encoded;
        try { encoded = Convert.ToBase64String(request); }
        finally { CryptographicOperations.ZeroMemory(request); }
        // This script is sent on protected SSH stdin. The credential never
        // enters a command line, environment, file or error message.
        return DeployScripts.Context(paths) + """
            lock
            inspect >/dev/null
            [ "$owner" = app ] && [ "$version" = "$TARGET_VERSION" ] || exit 2
            case "$pending" in none|applying|committed) ;; *) exit 2 ;; esac
            case "$(systemctl show -p ActiveState --value wdtt.service)" in inactive|failed) ;; *) exit 2 ;; esac
            [ "$active" = 0 ] || exit 2
            if [ -x "$OPERATION_TOOL" ]; then
            "$OPERATION_TOOL" util stopped-read "$CONFIG" "$BINARY" <<'WDTT_NATIVE_STOPPED'
            """ + $"\n{encoded}\nWDTT_NATIVE_STOPPED\n" + """
            else
            python3 - "$CONFIG" "$BINARY" <<'WDTT_STOPPED_READ'
            import base64,hmac,json,os,stat,subprocess,sys
            """ + $"\nrequest=json.loads(base64.b64decode('{encoded}',validate=True))\n" + """
            try:
                path=sys.argv[1]+'/passwords.json'
                info=os.lstat(path)
                if not stat.S_ISREG(info.st_mode) or info.st_nlink!=1 or info.st_uid!=os.geteuid() or info.st_mode&0o077 or not 0<info.st_size<=5000000: raise ValueError()
                with open(path,'rb') as file: database=json.loads(file.read(5000001))
                if not hmac.compare_digest(database['main_password'].encode('utf-8'),request['main_password'].encode('utf-8')):
                    print('{"ok":false}');sys.exit(0)
                args=request['args']
                if args!=['list'] and not (len(args)==3 and args[:2]==['backup-export','--id']): raise ValueError()
                # Existing Go owns database decoding and backup verification.
                # Only these read operations are allowed, under the Deploy lock.
                result=subprocess.run([sys.argv[2],'admin','--config-dir',sys.argv[1],'--offline']+args,stdout=sys.stdout.buffer,stderr=subprocess.DEVNULL,timeout=90)
                if result.returncode not in (0,1): raise ValueError()
            except Exception:
                sys.exit(2)
            WDTT_STOPPED_READ
            fi
            """ + "\n";
    }
    private static void Hash(string value) { if (!Regex.IsMatch(value, @"\A[0-9a-f]{64}\z")) throw new ArgumentException(); }
    internal const string MountSafety = """
        (
          while IFS=' ' read -r mount_id mount_parent mount_device mount_root mount_path mount_rest; do
            printf -v mount_path '%b' "$mount_path"
            case "$mount_path" in "$CONFIG"|"$CONFIG"/*|"$BINARY"|"$UNIT") exit 2 ;; esac
          done < /proc/self/mountinfo
        )
        """;
    private const string Fingerprint = """
        python3 - "$CONFIG" <<'WDTT_RESTORE_FINGERPRINT'
        import hashlib,json,os,stat,sys
        def unique(pairs):
            out={}
            for k,v in pairs:
                if k in out: raise ValueError('duplicate field')
                out[k]=v
            return out
        def stable(database):
            # Only the documented telemetry fields are ignored. Password and
            # device map keys remain data, even if they look like field names.
            database={k:v for k,v in database.items() if k not in ('admin_down_bytes','admin_up_bytes','admin_traffic')}
            database['passwords']={name:{k:v for k,v in entry.items() if k not in ('down_bytes','up_bytes','traffic')} for name,entry in database['passwords'].items()}
            database['devices']={name:{k:v for k,v in entry.items() if k!='last_seen_at'} for name,entry in database['devices'].items()}
            return database
        digest=hashlib.sha256()
        for name,limit in [('passwords.json',5000000),('wg-keys.dat',4096),('outbound-profile.env',2000000),('backup-policy.json',65536)]:
            path=os.path.join(sys.argv[1],name)
            digest.update(name.encode()+b'\0')
            if not os.path.lexists(path):
                if name in ('passwords.json','wg-keys.dat'): raise ValueError('missing file')
                digest.update(b'absent\0');continue
            info=os.lstat(path)
            if not stat.S_ISREG(info.st_mode) or info.st_nlink!=1 or info.st_uid!=os.geteuid() or info.st_mode&0o022 or not 0<info.st_size<=limit: raise ValueError('unsafe file')
            with open(path,'rb') as file: data=file.read(limit+1)
            if len(data)>limit: raise ValueError('oversized file')
            if name=='passwords.json': data=json.dumps(stable(json.loads(data,object_pairs_hook=unique)),sort_keys=True,separators=(',',':'),ensure_ascii=True).encode()
            digest.update(data+b'\0')
        print(digest.hexdigest())
        WDTT_RESTORE_FINGERPRINT
        """;
    internal static string Inspect(DeployPaths? paths = null) => DeployScripts.Context(paths) + DeployScripts.InspectionPrerequisites("WDTT_RESTORE_BLOCKED") +
        "command -v python3 >/dev/null || { echo WDTT_RESTORE_BLOCKED=python; exit 0; }\nif ! {\n" + MountSafety +
        "\n} 2>/dev/null; then echo WDTT_RESTORE_BLOCKED=mount; exit 0; fi\ninspect\nconfiguration_hash=$(\n" + Fingerprint + "\n)\nprintf 'WDTT_RESTORE_V1|%s\\n' \"$configuration_hash\"\n";

    internal static string Apply(string attempt, string stage, string expected, string configuration, string payloadHash,
        DeployPaths? paths = null, string? failureForTests = null)
    {
        if (!Guid.TryParseExact(attempt, "D", out _) || paths == null && !Regex.IsMatch(stage, @"\A/var/tmp/wdtt-plus-restore-[0-9a-f]{32}\z")) throw new ArgumentException();
        Hash(expected); Hash(configuration); Hash(payloadHash);
        return DeployScripts.Context(paths) + $"ATTEMPT={DeployScripts.Quote(attempt)}\nSTAGE={DeployScripts.Quote(stage)}\nEXPECTED={DeployScripts.Quote(expected)}\nEXPECTED_CONFIG={DeployScripts.Quote(configuration)}\nPAYLOAD_HASH={DeployScripts.Quote(payloadHash)}\n" + """
            lock
            if [ "$PRODUCTION" = 1 ]; then [ "$(id -u)" = 0 ] || exit 2; fi
            for tool in python3 cp cmp diff sha256sum find sort xargs stat mktemp du df awk flock install; do command -v "$tool" >/dev/null || exit 2; done
            inspect >/dev/null
            [ "$owner" = app ] && [ "$version" = "$TARGET_VERSION" ] && [ "$pending" = none ] && [ "$fingerprint" = "$EXPECTED" ] || exit 2
            configuration_hash=$(
            """ + "\n" + Fingerprint + "\n)\n[ \"$configuration_hash\" = \"$EXPECTED_CONFIG\" ] || exit 2\n" + MountSafety + "\n" + """
            tree "$STAGE" && [ "$(stat -c %a "$STAGE")" = 700 ] && [ "$(stat -c %u "$STAGE")" = "$(id -u)" ] || exit 2
            regular "$STAGE/payload.json" && [ "$(stat -c %a "$STAGE/payload.json")" = 600 ] && [ "$(sha256sum "$STAGE/payload.json" | cut -d ' ' -f1)" = "$PAYLOAD_HASH" ] || exit 2
            # Decode fixed, bounded names before stopping WDTT. No archive paths,
            # shell text, executable files, or symlinks are taken from a document.
            python3 - "$STAGE" <<'WDTT_RESTORE_DECODE'
            import base64,hashlib,json,os,sys
            def unique(pairs):
                out={}
                for k,v in pairs:
                    if k in out: raise ValueError('duplicate field')
                    out[k]=v
                return out
            stage=sys.argv[1]
            with open(stage+'/payload.json','rb') as file: raw=file.read(12000001)
            if len(raw)>12000000: raise ValueError('oversized payload')
            payload=json.loads(raw,object_pairs_hook=unique)
            limits={'passwords.json':5000000,'wg-keys.dat':4096,'outbound-profile.env':2000000,'backup-policy.json':65536}
            if not isinstance(payload,dict) or not {'passwords.json','wg-keys.dat'}<=payload.keys() or not payload.keys()<=limits.keys(): raise ValueError('invalid files')
            data={}
            for name,entry in payload.items():
                if set(entry)!=set(('data_b64','sha256')) or len(entry['data_b64'])>4*((limits[name]+2)//3): raise ValueError('invalid entry')
                decoded=base64.b64decode(entry['data_b64'],validate=True)
                if not 0<len(decoded)<=limits[name] or hashlib.sha256(decoded).hexdigest()!=entry['sha256']: raise ValueError('invalid checksum')
                decoded.decode('utf-8');data[name]=decoded
            db=json.loads(data['passwords.json'],object_pairs_hook=unique)
            if not isinstance(db.get('main_password'),str) or not 0<len(db['main_password'])<=1024 or not isinstance(db.get('passwords'),dict) or not isinstance(db.get('devices'),dict): raise ValueError('invalid database')
            if len(db['passwords'])>500 or len(db['devices'])>2048: raise ValueError('too many records')
            keys=data['wg-keys.dat'].decode().split()
            if len(keys)!=4 or any(len(base64.b64decode(k,validate=True))!=32 for k in keys): raise ValueError('invalid keys')
            if 'backup-policy.json' in data:
                policy=json.loads(data['backup-policy.json'],object_pairs_hook=unique)
                if type(policy.get('enabled')) is not bool or type(policy.get('interval_hours')) is not int or not 6<=policy['interval_hours']<=168 or type(policy.get('retention_count')) is not int or not 2<=policy['retention_count']<=90: raise ValueError('invalid policy')
            for name,decoded in data.items():
                with open(stage+'/'+name,'xb') as file: file.write(decoded);file.flush();os.fsync(file.fileno())
                os.chmod(stage+'/'+name,0o600)
            WDTT_RESTORE_DECODE
            # Validate every Go-owned nested field before stopping the service.
            # The existing offline list only reads this protected staged copy.
            "$BINARY" admin --config-dir "$STAGE" --offline list >/dev/null 2>&1 || exit 2
            required=$((32768 + $(du -sk "$CONFIG" "$BINARY" "$UNIT" | awk '{sum+=$1} END {print sum}')))
            available=$(df -Pk "$(dirname "$BACKUP")" | awk 'NR==2 {print $4}')
            [ "$available" -ge "$required" ] || exit 2
            """ + "\n" + DeployScripts.PrepareTransaction() + """
            # Detect a configuration/owner change during shutdown as well.
            configuration_hash=$(
            """ + "\n" + Fingerprint + "\n)\n[ \"$configuration_hash\" = \"$EXPECTED_CONFIG\" ] || exit 2\n" + """
            for name in passwords.json wg-keys.dat outbound-profile.env backup-policy.json; do
              [ -e "$STAGE/$name" ] || continue
              [ ! -e "$CONFIG/$name" ] || regular "$CONFIG/$name" || exit 2
              replacement=$(mktemp "$CONFIG/.wdtt-restore.XXXXXX")
              install -m 600 "$STAGE/$name" "$replacement"
              cmp -s "$STAGE/$name" "$replacement"
              mv -f -- "$replacement" "$CONFIG/$name"
            done
            """ + "\n" + (failureForTests ?? "") + """
            cmp -s "$BACKUP/wdtt-server" "$BINARY" && cmp -s "$BACKUP/wdtt.service" "$UNIT"
            for name in passwords.json wg-keys.dat outbound-profile.env backup-policy.json; do
              [ ! -e "$STAGE/$name" ] || cmp -s "$STAGE/$name" "$CONFIG/$name"
            done
            if [ "$active" = 1 ]; then systemctl start wdtt; systemctl is-active --quiet wdtt; fi
            trap - EXIT HUP INT TERM
            echo WDTT_RESTORE_APPLY=ok
            """;
    }
    internal static string Commit(string attempt, string binary, string unit, string configuration, DeployPaths? paths = null)
    {
        if (!Guid.TryParseExact(attempt, "D", out _)) throw new ArgumentException(); Hash(binary); Hash(unit); Hash(configuration);
        return DeployScripts.Context(paths) + $"lock\nbackup_valid && [ \"$(cat \"$BACKUP/attempt\")\" = {DeployScripts.Quote(attempt)} ] && [ \"$(cat \"$BACKUP/state\")\" = applying ] || exit 2\n" +
            "inspect >/dev/null\n" + $"[ \"$owner\" = app ] && [ \"$binary_hash\" = {DeployScripts.Quote(binary)} ] && [ \"$unit_hash\" = {DeployScripts.Quote(unit)} ] || exit 2\n" +
            "[ \"$active\" = \"$([ -f \"$BACKUP/was_active\" ] && echo 1 || echo 0)\" ] && [ \"$enabled\" = \"$([ -f \"$BACKUP/was_enabled\" ] && echo 1 || echo 0)\" ] || exit 2\n" +
            "configuration_hash=$(\n" + Fingerprint + $"\n)\n[ \"$configuration_hash\" = {DeployScripts.Quote(configuration)} ] || exit 2\nphase committed\necho WDTT_RESTORE_COMMIT=ok\n";
    }
}
