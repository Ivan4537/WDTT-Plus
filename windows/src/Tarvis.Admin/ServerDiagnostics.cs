using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Tarvis.Core;

namespace Tarvis.Admin;

public sealed record ServerDiagnosticItem(string Title, string Status, string Detail, bool Warning = false);
public sealed record ServerDiagnosticReport(DateTimeOffset CheckedAt, IReadOnlyList<ServerDiagnosticItem> Items)
{
    public string Text(int slot)
    {
        var text = new StringBuilder("Диагностика сервера TARVIS\nФормат отчёта: 1\n");
        text.AppendLine("Проверено: " + CheckedAt.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss zzz", CultureInfo.InvariantCulture));
        text.AppendLine($"Сохранённый профиль: {slot + 1}; проверка через его SSH-доступ");
        foreach (var item in Items) text.AppendLine($"\n[{(item.Warning ? "WARN" : "INFO")}] {item.Title}: {item.Status}\n{item.Detail}");
        text.AppendLine("\nАдреса, имена клиентов, пароли, ключи, ссылки и ВК-хеши не включены. Прослушивание порта не доказывает доступность через TURN или интернет.");
        return text.ToString();
    }
}

public sealed class ServerDiagnostics(IDeployTransport transport, AdminClient admin)
{
    public async Task<ServerDiagnosticReport> CollectAsync(ServerAccess target, int dtls, int wg, CancellationToken token = default)
    {
        target = JsonSerializer.Deserialize<ServerAccess>(JsonSerializer.Serialize(target))!; target.Validate();
        if (dtls is < 1 or > 65535 || wg is < 1 or > 65535) throw new ArgumentException();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(TimeSpan.FromSeconds(60));
        var items = new List<ServerDiagnosticItem>();
        bool sshRejected = false;
        long began = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        try
        {
            // Host facts need no elevation. Read-only admin authentication is checked separately.
            var unprivileged = JsonSerializer.Deserialize<ServerAccess>(JsonSerializer.Serialize(target))!; unprivileged.Sudo = false;
            await using var peer = await transport.OpenAsync(unprivileged, deadline.Token);
            string output = await peer.RunAsync(Script(dtls, wg), mutating: false, deadline.Token);
            long ended = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            items.Add(new("SSH и ключ сервера", "Проверены", "Соединение установлено с проверкой сохранённого ключа хоста."));
            items.AddRange(Parse(output, began, ended));
        }
        catch (AdminException error)
        {
            sshRejected = error.Code is "host_key" or "authentication" or "private_key";
            items.Add(new("SSH и проверка системы", "Не завершена", error.Message, true));
        }
        catch (InvalidDataException) { items.Add(new("Проверка системы", "Ответ не распознан", "Системные сведения не подтверждены. Управление TARVIS проверяется отдельно.", true)); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { items.Add(new("Проверка системы", "Превышено время ожидания", "Сохранён доступный результат; состояние остальных проверок не подтверждено.", true)); }
        token.ThrowIfCancellationRequested();
        bool adminAvailable = false;
        if (!deadline.IsCancellationRequested && !sshRejected)
        {
            try
            {
                var result = await admin.RunAsync(target, AdminOperation.List(), deadline.Token);
                adminAvailable = true;
                items.Add(new("Управление TARVIS", "Доступно", $"Версия сервера: {result.ServerVersion}; клиентов: {result.Clients.Count}; активных: {result.Clients.Count(x => x.Status == "active")}; устройств привязано: {result.Clients.Count(x => x.Bound)}."));
                items.Add(new("Возможности сервера", "Получены", $"Лимиты клиентов: {(result.ClientLimitsSupported ? "поддерживаются" : "не подтверждены")}; раздельные лимиты: {(result.DirectionalLimitsSupported ? "поддерживаются" : "не подтверждены")}."));
                if (Regex.IsMatch(result.DefaultPorts, @"\A[0-9]{1,5},[0-9]{1,5},[0-9]{1,5}\z"))
                    items.Add(new("Порты новых подключений", result.DefaultPorts, $"Сохранённые порты этого профиля: DTLS {dtls}, WireGuard {wg}. Параметры новых ссылок могут отличаться от работающей службы."));
            }
            catch (AdminException error) { items.Add(new("Управление TARVIS", "Проверка не пройдена", error.Message, true)); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            { items.Add(new("Управление TARVIS", "Не проверено вовремя", "Проверка службы и главного пароля не завершена.", true)); }
        }
        else items.Add(new("Управление TARVIS", "Не проверено", sshRejected ? "Сначала исправьте SSH-доступ. Повторная отправка учётных данных не выполнялась." : "Исчерпано время диагностики.", true));
        if (adminAvailable && !deadline.IsCancellationRequested)
        {
            try
            {
                var backup = (await admin.RunAsync(target, AdminOperation.Backups(), deadline.Token)).Backups;
                items.Add(backup == null ? new("Резервные копии", "Сведения не получены", "Сервер не вернул состояние резервного копирования.", true)
                    : new("Резервные копии", backup.Enabled ? "Включены" : "Выключены", backup.Describe(), backup.Broken > 0 || backup.LastAttemptFailed));
            }
            catch (AdminException error) { items.Add(new("Резервные копии", "Не проверены", error.Message, true)); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            { items.Add(new("Резервные копии", "Не проверены вовремя", "Остальные результаты сохранены.", true)); }
        }
        token.ThrowIfCancellationRequested();
        return new(DateTimeOffset.UtcNow, items);
    }

    public static IReadOnlyList<ServerDiagnosticItem> Parse(string output, long began, long ended)
    {
        if (output.Length > 32768) throw new InvalidDataException();
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string line in output.Split('\n').Take(100))
        {
            int split = line.IndexOf('=');
            if (split <= 0 || split > 30 || line.Length > 160) continue;
            string key = line[..split], value = line[(split + 1)..].Trim();
            if (!values.TryAdd(key, value)) values[key] = ""; // Duplicated facts are untrusted.
        }
        var items = new List<ServerDiagnosticItem>();
        string Number(string key) => values.TryGetValue(key, out var v) && Regex.IsMatch(v, @"\A[0-9]{1,15}\z") ? v : "не проверено";
        string Choice(string key, params string[] choices) => values.TryGetValue(key, out var v) && choices.Contains(v) ? v : "не проверено";
        string distro = Choice("OS", "ubuntu", "debian", "centos", "fedora", "alpine", "arch", "rocky", "almalinux", "opensuse", "unknown");
        string version = values.GetValueOrDefault("OS_VERSION", "");
        if (!Regex.IsMatch(version, @"\A[0-9.]{1,20}\z")) version = "не определена";
        items.Add(new("Система", distro, $"Версия: {version}; архитектура: {Choice("ARCH", "x86_64", "aarch64", "armv7l", "i686")}; ядер CPU: {Number("CPU")}; время работы, с: {Number("UPTIME")}."));
        string Size(string key) => long.TryParse(Number(key), out long kb) && kb <= long.MaxValue / 1024 ? DataSize.Format(kb * 1024) : "не проверено";
        items.Add(new("Ресурсы", "Снимок состояния", $"Память: всего {Size("MEM_TOTAL")}, доступно {Size("MEM_AVAILABLE")}; диск: свободно {Size("DISK_AVAILABLE")}; занято: {Number("DISK_USED")} %."));
        items.Add(new("Журнал службы", Choice("JOURNAL", "read", "unavailable"), $"Среди последних 100 сообщений за сутки: ошибок аутентификации RTP {Number("AEAD_ERRORS")}, паник {Number("PANICS")}. Содержимое журнала не экспортируется."));
        string active = Choice("SERVICE", "active", "inactive", "failed", "activating", "deactivating", "unknown");
        items.Add(new("Служба TARVIS", active, $"Перезапусков: {Number("RESTARTS")}; код завершения: {Number("EXIT_CODE")}; автозапуск: {Choice("ENABLED", "enabled", "disabled", "static", "masked", "unknown")}.", active != "active"));
        foreach (var pair in new[] { ("DTLS_LISTEN", "UDP-порт DTLS"), ("WG_LISTEN", "UDP-порт WireGuard"), ("TUN", "Интерфейс wdtt0"), ("FORWARD", "Пересылка IPv4"), ("DNS", "DNS сервера"), ("ADMIN_SOCKET", "Локальный сокет управления") })
        {
            string result = Choice(pair.Item1, "yes", "no", "unknown");
            items.Add(new(pair.Item2, result == "yes" ? "Подтверждено" : result == "no" ? "Не обнаружено" : "Не проверено", "Состояние на момент проверки.", result != "yes"));
        }
        string https = Number("HTTPS");
        items.Add(new("HTTPS с сервера", https, "Контрольный адрес Cloudflare; проверка выполняется с самого сервера, а не через VPN компьютера.", https != "204"));
        if (long.TryParse(Number("UTC"), out long utc) && utc > 0 && ended >= began)
        {
            long skew = utc - (began + (ended - began) / 2);
            items.Add(new("Часы сервера", $"Разница с компьютером: {skew} с", $"Неопределённость оценки: до {ended - began} с. Сравнение зависит от правильности часов компьютера.", Math.Abs(skew) > 120 + ended - began));
        }
        if (values.GetValueOrDefault("END") != "1") items.Add(new("Полнота отчёта", "Неполный результат", "Не получено подтверждение завершения всех проверок.", true));
        return items;
    }

    internal static string Script(int dtls, int wg) => $$"""
        set +e
        export LC_ALL=C
        printf 'FORMAT=1\n'
        printf 'UTC='; date -u +%s
        printf 'ARCH='; uname -m
        printf 'OS='; sed -n 's/^ID=//p' /etc/os-release 2>/dev/null | tr -d '"' | head -c 30; printf '\n'
        printf 'OS_VERSION='; sed -n 's/^VERSION_ID=//p' /etc/os-release 2>/dev/null | tr -d '"' | head -c 20; printf '\n'
        printf 'CPU='; getconf _NPROCESSORS_ONLN 2>/dev/null
        printf 'UPTIME='; cut -d. -f1 /proc/uptime 2>/dev/null
        awk '/^MemTotal:/ {print "MEM_TOTAL=" $2} /^MemAvailable:/ {print "MEM_AVAILABLE=" $2}' /proc/meminfo 2>/dev/null
        df -Pk /var/lib 2>/dev/null | awk 'NR==2 {print "DISK_AVAILABLE=" $4; gsub(/%/,"",$5);print "DISK_USED=" $5}'
        state=$(timeout 4 systemctl is-active wdtt.service 2>/dev/null); printf 'SERVICE=%s\n' "${state:-unknown}"
        state=$(timeout 4 systemctl is-enabled wdtt.service 2>/dev/null); printf 'ENABLED=%s\n' "${state:-unknown}"
        printf 'RESTARTS=%s\n' "$(timeout 4 systemctl show wdtt.service -p NRestarts --value 2>/dev/null)"
        printf 'EXIT_CODE=%s\n' "$(timeout 4 systemctl show wdtt.service -p ExecMainStatus --value 2>/dev/null)"
        if logs=$(timeout 4 journalctl -u wdtt.service --since '24 hours ago' -n 100 -o cat --no-pager 2>/dev/null); then
          echo JOURNAL=read
          printf 'AEAD_ERRORS=%s\n' "$(printf '%s\n' "$logs" | grep -cF 'RTP AEAD auth failed')"
          printf 'PANICS=%s\n' "$(printf '%s\n' "$logs" | grep -cF 'panic:')"
        else echo JOURNAL=unavailable; fi
        if command -v ss >/dev/null 2>&1; then
          listeners=$(timeout 3 ss -H -lnu 2>/dev/null)
          if printf '%s\n' "$listeners" | awk '{print $4}' | grep -Eq ':{{dtls}}$'; then echo DTLS_LISTEN=yes; else echo DTLS_LISTEN=no; fi
          if printf '%s\n' "$listeners" | awk '{print $4}' | grep -Eq ':{{wg}}$'; then echo WG_LISTEN=yes; else echo WG_LISTEN=no; fi
        else printf 'DTLS_LISTEN=unknown\nWG_LISTEN=unknown\n'; fi
        if [ -d /sys/class/net/wdtt0 ]; then echo TUN=yes; else echo TUN=no; fi
        if [ "$(cat /proc/sys/net/ipv4/ip_forward 2>/dev/null)" = 1 ]; then echo FORWARD=yes; else echo FORWARD=no; fi
        if [ ! -d /run/wdtt ] || [ -x /run/wdtt ]; then
          if [ -S /run/wdtt/admin.sock ]; then echo ADMIN_SOCKET=yes; else echo ADMIN_SOCKET=no; fi
        else echo ADMIN_SOCKET=unknown; fi
        if command -v getent >/dev/null 2>&1; then
          if timeout 5 getent ahostsv4 vk.com >/dev/null 2>&1; then echo DNS=yes; else echo DNS=no; fi
        else echo DNS=unknown; fi
        if command -v curl >/dev/null 2>&1; then
          code=$(curl --proto '=https' --max-time 5 -sS -o /dev/null -w '%{http_code}' https://cp.cloudflare.com/generate_204 2>/dev/null)
          printf 'HTTPS=%s\n' "$code"
        else echo HTTPS=unknown; fi
        echo END=1
        """;
}
