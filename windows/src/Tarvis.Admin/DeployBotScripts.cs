namespace Tarvis.Admin;

internal static class DeployBotScripts
{
    // Called with the service stopped and the entire previous installation backed
    // up. Secrets arrive only in a mode-600 upload, never in shell text or argv.
    internal static string ApplyAndVerify() => """
        regular "$STAGE/bot-settings.json" && [ "$(stat -c %a "$STAGE/bot-settings.json")" = 600 ]
        regular "$CONFIG/passwords.json"
        bot_baseline=
        if [ -f "$BACKUP/had_config" ]; then bot_baseline="$BACKUP/config"; fi
        if [ -x "$OPERATION_TOOL" ]; then
        "$OPERATION_TOOL" util bot "$CONFIG" "$STAGE/bot-settings.json" "$bot_baseline" "$REINSTALL"
        else
        python3 - "$CONFIG" "$STAGE/bot-settings.json" "$bot_baseline" "$REINSTALL" <<'WDTT_BOT_SETTINGS'
        import filecmp,json,os,re,stat,sys,tempfile
        def unique(pairs):
            value={}
            for key,item in pairs:
                if key in value: raise ValueError()
                value[key]=item
            return value
        def load(path,limit=64000000):
            info=os.lstat(path)
            if not stat.S_ISREG(info.st_mode) or info.st_nlink!=1 or not 0<info.st_size<=limit: raise ValueError()
            with open(path,'rb') as file: value=json.loads(file.read(limit+1),object_pairs_hook=unique)
            if not isinstance(value,dict): raise ValueError()
            return value
        def encoded(value):
            return json.dumps(value,ensure_ascii=False,sort_keys=True,separators=(',',':'),allow_nan=False).encode('utf-8')
        def inventory(root):
            result={}
            for directory,dirs,files in os.walk(root,followlinks=False):
                for name in dirs+files:
                    path=os.path.join(directory,name); info=os.lstat(path)
                    if not (stat.S_ISDIR(info.st_mode) or stat.S_ISREG(info.st_mode)): raise ValueError()
                    result[os.path.relpath(path,root)]=stat.S_ISDIR(info.st_mode)
            return result
        def verify_tree(before,after):
            old=inventory(before); new=inventory(after)
            if old!=new: raise ValueError()
            for name,directory in old.items():
                if not directory and name!='passwords.json' and not filecmp.cmp(os.path.join(before,name),os.path.join(after,name),shallow=False): raise ValueError()
        temporary=None
        try:
            root,request_path,baseline,reinstall=sys.argv[1:]
            request=load(request_path,2048)
            if set(request) not in ({'admin_id','bot_token'},{'admin_id','bot_token','disable'}): raise ValueError()
            if any(not isinstance(request[key],str) for key in ('admin_id','bot_token')): raise ValueError()
            disable=request.get('disable',False)
            if type(disable) is not bool: raise ValueError()
            admin=request['admin_id']; token=request['bot_token']
            if disable and (admin or token): raise ValueError()
            if admin or token:
                if not re.fullmatch(r'[0-9]{1,19}',admin) or not 0<int(admin)<=9223372036854775807 or len(token)>256 or not re.fullmatch(r'[0-9]+:[A-Za-z0-9_-]+',token): raise ValueError()
            path=os.path.join(root,'passwords.json'); current=load(path); expected=dict(current)
            old=load(os.path.join(baseline,'passwords.json')) if baseline else None
            if old is not None and reinstall!='1':
                verify_tree(baseline,root)
                if encoded(current)!=encoded(old): raise ValueError()
            if disable:
                expected.update(admin_id='',bot_token='')
            elif admin and token:
                expected.update(admin_id=admin,bot_token=token)
            elif old is not None and reinstall=='1':
                # Reset clients/keys as requested, but empty bot fields still
                # mean keep. Preserve even a legacy partial configuration.
                for key in ('admin_id','bot_token'):
                    if key in old:
                        if not isinstance(old[key],str): raise ValueError()
                        expected[key]=old[key]
            if encoded(current)!=encoded(expected):
                info=os.lstat(path)
                fd,temporary=tempfile.mkstemp(prefix='.bot-settings-',dir=root)
                with os.fdopen(fd,'wb') as file:
                    os.fchmod(file.fileno(),0o600)
                    os.fchown(file.fileno(),info.st_uid,info.st_gid)
                    file.write(encoded(expected)); file.flush(); os.fsync(file.fileno())
                os.replace(temporary,path); temporary=None
                directory=os.open(root,os.O_RDONLY|os.O_DIRECTORY)
                try: os.fsync(directory)
                finally: os.close(directory)
            if encoded(load(path))!=encoded(expected): raise ValueError()
            if old is not None and reinstall!='1': verify_tree(baseline,root)
        except Exception:
            print('WDTT_DEPLOY_BOT=verification_failed',file=sys.stderr)
            sys.exit(3)
        finally:
            if temporary is not None: os.unlink(temporary)
        WDTT_BOT_SETTINGS
        fi
        """ + "\n";
}
