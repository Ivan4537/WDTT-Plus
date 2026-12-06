package com.wdtt.plus.ui

import com.wdtt.plus.DeviceCheckItem
import com.wdtt.plus.DeviceCheckSeverity
import com.wdtt.plus.TunnelParams
import org.json.JSONObject

// The password travels only in the framed SSH stdin, never in the command,
// process arguments, files or diagnostic output. Only fixed result codes leave
// this read-only comparison. Keep lifecycle rules aligned with server.go.
internal fun serverPasswordDiagnosticPayload(password: String): String =
    JSONObject().put("password", password).toString() + "\n"

internal fun serverPasswordDiagnosticCommand(configPath: String = "/etc/wdtt/passwords.json"): String {
    val python = """
        import hmac, json, os, stat, sys, time

        def result(value):
            print("WDTT_PASSWORD_CHECK=" + value)

        def unique_object(pairs):
            value = {}
            for key, item in pairs:
                if key in value:
                    raise ValueError()
                value[key] = item
            return value

        def check():
            request = json.loads(sys.stdin.buffer.read(65537), object_pairs_hook=unique_object)
            password = request.get("password")
            if not isinstance(password, str) or not password:
                raise ValueError()
            fd = os.open(sys.argv[1], os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
            with os.fdopen(fd, "rb") as source:
                info = os.fstat(source.fileno())
                if not stat.S_ISREG(info.st_mode) or info.st_mode & 0o077 or not 0 < info.st_size <= 5000000:
                    raise ValueError()
                raw = source.read(5000001)
            if len(raw) > 5000000:
                raise ValueError()
            database = json.loads(raw, object_pairs_hook=unique_object)
            main = database.get("main_password")
            passwords = database.get("passwords", {})
            if not isinstance(main, str) or not isinstance(passwords, dict):
                raise ValueError()
            encoded = password.encode("utf-8")
            if main and hmac.compare_digest(main.encode("utf-8"), encoded):
                return "match_owner"
            entry = passwords.get(password)
            if entry is None:
                return "mismatch"
            if not isinstance(entry, dict):
                raise ValueError()
            disabled = entry.get("is_deactivated", False)
            expires = entry.get("expires_at", 0)
            purge = entry.get("purge_after", 0)
            if type(disabled) is not bool or type(expires) is not int or type(purge) is not int:
                raise ValueError()
            if disabled:
                return "disabled"
            now = int(time.time())
            deadline = max(expires, purge) if expires != 0 and purge != 0 else 0
            if expires < 0 or deadline > 0 and now >= deadline:
                return "purged"
            if expires != 0 and now >= expires:
                return "expired"
            return "match_client"

        try:
            result(check())
        except Exception:
            result("unavailable")
    """.trimIndent()
    return "if command -v python3 >/dev/null 2>&1; then " +
        "exec python3 -c ${shellQuote(python)} ${shellQuote(configPath)} 2>/dev/null; " +
        "else printf '%s\\n' 'WDTT_PASSWORD_CHECK=python_unavailable'; fi"
}

internal fun serverPasswordDiagnosticItem(
    output: String,
    connection: TunnelParams?,
    sshHost: String,
    directInspection: Boolean,
): DeviceCheckItem {
    val sameHost = connection?.peer?.substringBeforeLast(':')?.removeSurrounding("[", "]")
        ?.trimEnd('.')?.equals(sshHost.trim().removeSurrounding("[", "]").trimEnd('.'), ignoreCase = true) == true
    val code = Regex("WDTT_PASSWORD_CHECK=([a-z_]+)").matchEntire(output.trim())?.groupValues?.get(1)
    val base = "Проверена только база доступа /etc/wdtt/passwords.json на VPS, открытом через SSH. " +
        "Состояние ключей в памяти службы и путь телефон → TURN → VPS этим сравнением не проверяются. " +
        if (sameHost) "" else "Адрес туннеля отличается от адреса SSH; убедитесь, что оба ведут на один VPS. "
    val failedSeverity = if (sameHost) DeviceCheckSeverity.Error else DeviceCheckSeverity.Warning
    val (status, details, recommendation, severity) = when {
        connection == null -> PasswordCheckPresentation(
            "не проверен", "Параметры подключения выбранного профиля неполны или недоступны.",
            "Проверьте настройки в «Туннель» и повторите диагностику.", DeviceCheckSeverity.Warning,
        )
        !directInspection -> PasswordCheckPresentation(
            "не проверен", "Для сравнения пароля выбранного профиля нужен прямой SSH-доступ. Через резервный канал сравнение не выполнялось.",
            "Повторите диагностику при доступном SSH.", DeviceCheckSeverity.Info,
        )
        code == "match_owner" || code == "match_client" -> PasswordCheckPresentation(
            "совпадает с базой", base +
                (if (code == "match_owner") "Пароль выбранного профиля совпадает с основным паролем VPS." else
                    "Пароль выбранного профиля найден в записи клиента; запись не отключена, срок доступа не истёк.") +
                " Прочие ограничения доступа не проверялись.",
            "При отказе WRAP сопоставьте журнал службы с попыткой подключения; совпадение с файлом базы не подтверждает успешное рукопожатие.",
            if (sameHost) DeviceCheckSeverity.Ok else DeviceCheckSeverity.Warning,
        )
        code == "mismatch" -> PasswordCheckPresentation(
            "не совпадает с базой", base + "Пароль выбранного профиля не найден среди записей доступа этого VPS.",
            "Проверьте адрес сервера и пароль подключения в «Туннель» либо импортируйте актуальную ссылку. Пароль SSH и поле установки в «Деплой» не заменяют пароль туннеля.", failedSeverity,
        )
        code == "disabled" -> PasswordCheckPresentation(
            "запись отключена", base + "Пароль найден, но соответствующая запись доступа отключена.",
            "Проверьте состояние записи в управлении сервером.", failedSeverity,
        )
        code == "expired" || code == "purged" -> PasswordCheckPresentation(
            "срок доступа истёк", base + "Пароль найден, но срок доступа этой записи истёк. " +
                if (code == "expired") "Сохранение записи в базе не означает действующий доступ." else "Срок хранения также завершён либо запись недействительна; ключ исключается из WRAP.",
            "Проверьте срок и состояние записи в управлении сервером.", failedSeverity,
        )
        else -> PasswordCheckPresentation(
            "не проверен", if (code == "python_unavailable") "На VPS нет python3 для безопасного сравнения с базой доступа." else
                "Базу доступа не удалось безопасно прочитать или команда сравнения не завершилась. Несовпадение пароля не установлено.",
            "Проверьте доступность python3, права SSH/root и защищённого файла базы, затем повторите диагностику.", DeviceCheckSeverity.Warning,
        )
    }
    return DeviceCheckItem("Пароль подключения", status, details, recommendation, severity)
}

private data class PasswordCheckPresentation(
    val status: String,
    val details: String,
    val recommendation: String,
    val severity: DeviceCheckSeverity,
)
