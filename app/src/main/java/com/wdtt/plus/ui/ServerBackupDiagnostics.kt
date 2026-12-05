package com.wdtt.plus.ui

// Only metadata, never snapshot documents. Python is optional; missing tools are explicit.
internal fun serverBackupMetadataDiagnosticsScript(pathPrefix: String = ""): String = """
    WDTT_BACKUP_METADATA=""
    if wdtt_diag_cmd python3 && wdtt_diag_cmd timeout; then
      WDTT_BACKUP_METADATA="${'$'}(timeout 3 python3 - ${shellQuote(pathPrefix.trimEnd('/'))} <<'WDTT_BACKUP_DIAG_PY'
import os, sys, json, stat, datetime, re, itertools, time
prefix = sys.argv[1]
config = prefix + '/etc/wdtt'
root = prefix + '/var/lib/wdtt-server-installer/backups/user'
def safe_parents(path):
    parent = os.path.dirname(path)
    while True:
        if not stat.S_ISDIR(os.lstat(parent).st_mode): raise ValueError()
        next_parent = os.path.dirname(parent)
        if parent == next_parent: return
        parent = next_parent
def metadata(path):
    safe_parents(path)
    try: fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW)
    except FileNotFoundError: return {}
    with os.fdopen(fd, 'rb') as stream:
        info = os.fstat(stream.fileno())
        if not stat.S_ISREG(info.st_mode) or info.st_size > 65536: raise ValueError()
        data = stream.read(65537)
        if len(data) > 65536: raise ValueError()
        value = json.loads(data)
        if type(value) is not dict: raise ValueError()
        return value
def stamp(value):
    if type(value) is not int or not 0 < value <= 253402300799: return 'не зафиксировано'
    return datetime.datetime.fromtimestamp(value, datetime.timezone.utc).isoformat()
try:
    policy = metadata(config + '/backup-policy.json')
    enabled = policy.get('enabled', False)
    interval = policy.get('interval_hours', 24) or 24
    retain = policy.get('retention_count', 14) or 14
    if type(enabled) is not bool or type(interval) is not int or type(retain) is not int: raise ValueError()
    if not 6 <= interval <= 168 or not 2 <= retain <= 90: raise ValueError()
    if not os.path.lexists(root):
        print('Каталог копий отсутствует; включено=%s; интервал=%d ч; хранить=%d. Последний успех не подтверждён.' % (enabled, interval, retain))
    else:
        state = metadata(root + '/state.json')
        attempt = state.get('last_attempt_at', 0)
        success = state.get('last_success_at', 0)
        if type(attempt) is not int or type(success) is not int or not 0 <= attempt <= 253402300799 or not 0 <= success <= 253402300799: raise ValueError()
        error = state.get('last_error', '')
        if type(error) is not str: raise ValueError()
        text = error.lower()
        error_code = 'нет' if not error else ('недостаточно прав' if 'permission denied' in text or 'нет прав' in text else ('нет места' if 'no space left' in text or 'места' in text else ('тайм-аут' if 'timeout' in text or 'deadline' in text else 'ошибка зафиксирована; произвольный текст скрыт')))
        count, limited = 0, False
        snapshots = root + '/snapshots'
        if os.path.lexists(snapshots):
            safe_parents(snapshots + '/entry')
            with os.scandir(snapshots) as entries:
                sampled = list(itertools.islice(entries, 101))
                limited = len(sampled) > 100
                count = sum(e.is_file(follow_symlinks=False) and re.fullmatch(r'[0-9]{8}T[0-9]{6}Z-[0-9a-f]{12}\.wdtt-snapshot', e.name) is not None for e in sampled)
        next_at = success + interval * 3600 if success else int(time.time())
        if error and attempt > success and next_at <= time.time(): next_at = max(next_at, attempt + 900)
        print('Включено=%s; интервал=%d ч; хранить=%d; найдено файлов=%d; ограничение списка=%s. Последняя попытка=%s; успех=%s; следующая=%s; ошибка=%s. Исправность содержимого и число исправных копий не проверяются.' % (enabled, interval, retain, count, limited, stamp(attempt), stamp(success), stamp(next_at) if enabled else 'выключено', error_code))
except Exception:
    print('Метаданные отсутствуют, повреждены или имеют небезопасный тип; сведения недоступны.')
WDTT_BACKUP_DIAG_PY
      )"
    fi
    wdtt_diag_emit "INFO" "Пользовательские резервные копии" "метаданные без проверки содержимого" "${'$'}{WDTT_BACKUP_METADATA:-Проверка недоступна: нужны python3 и timeout либо превышено время ожидания.} Диагностика не создаёт каталоги и не меняет права." "Полная проверка копий доступна в управлении резервными копиями."
""".trimIndent()
