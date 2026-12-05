using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Tarvis.Core;

public sealed record DiagnosticFact(string Section, string Label, string Value);
public sealed record ApplicationCrash(string Time, string AppVersion, string Module, string ModuleVersion, string ExceptionCode, string Offset);

public static class SupportDiagnostics
{
    public static string ComponentSha256(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return Convert.ToHexStringLower(SHA256.HashData(stream));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // An unavailable component must not abort the report or expose a path.
            return "не удалось прочитать";
        }
    }

    public static string Build(IEnumerable<DiagnosticFact> facts, string connection, string errors, IEnumerable<ApplicationCrash> crashes, bool networkReport = false)
    {
        var report = new StringBuilder(networkReport ? "Диагностика подключения TARVIS\n" : "Диагностика приложения и устройства TARVIS\n");
        report.AppendLine("Платформа: Windows\nФормат отчёта: 3");
        report.AppendLine("Собрано: " + DateTimeOffset.Now.ToString("dd.MM.yyyy HH:mm:ss zzz", CultureInfo.InvariantCulture));
        string section = "";
        foreach (var fact in facts.Take(100))
        {
            if (section != fact.Section) { section = fact.Section; report.AppendLine("\n" + section + ":"); }
            report.AppendLine(fact.Label + ": " + fact.Value);
        }
        report.AppendLine("\nПодключение:"); report.AppendLine(connection);
        report.AppendLine("\nСохранённые ошибки приложения:");
        string safe = SafeFailureLog(errors);
        report.AppendLine(safe.Length > 0 ? safe : "Нет доступных записей. Отсутствие записей не исключает сбой.");
        report.AppendLine("\nСбои Windows за последние семь дней:");
        var recent = crashes.Take(3).ToArray();
        if (recent.Length == 0) report.AppendLine("Нет доступных событий APPCRASH. Доступ к журналу проверяется отдельно.");
        foreach (var item in recent)
            report.AppendLine($"{item.Time}; приложение {item.AppVersion}; модуль {item.Module} {item.ModuleVersion}; исключение {item.ExceptionCode}; смещение {item.Offset}");
        return report.ToString();
    }

    public static string SafeFailureLog(string source)
    {
        // Only the metadata format written by FailureDiagnostics is allowed.
        // Never export arbitrary text from a locally edited or older log file.
        var safe = source.Split('\n').Select(x => x.TrimEnd('\r')).TakeLast(400).Where(line =>
            line.StartsWith("Действие: ", StringComparison.Ordinal) && JournalOperation.KnownAction(line["Действие: ".Length..]) ||
            line.StartsWith("Раздел: ", StringComparison.Ordinal) && JournalOperation.KnownSection(line[8..]) ||
            line is "Профиль: 1" or "Профиль: 2" or "Профиль: 3" or "Уровень: info" or "Уровень: warning" or "Уровень: error" ||
            line.StartsWith("Код: ", StringComparison.Ordinal) && FailureDiagnostics.KnownCode(line[5..]) ||
            Regex.IsMatch(line, @"\A[0-9TZ:.+\-]+ · (Interface|Runtime|Operation) · TARVIS [0-9.]+\z") ||
            Regex.IsMatch(line, @"\A[A-Za-z_][A-Za-z0-9_.+`]{0,180} · HRESULT 0x[0-9A-F]{8}\z") ||
            Regex.IsMatch(line, @"\A  [A-Za-z_][A-Za-z0-9_.+`<>]{0,220}\z"));
        return string.Join('\n', safe);
    }

    public static ApplicationCrash? ParseCrash(string xml)
    {
        if (xml.Length > 32768) return null;
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml), new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 32768 });
            var root = XDocument.Load(reader); XNamespace ns = "http://schemas.microsoft.com/win/2004/08/events/event";
            var data = root.Descendants(ns + "Data").Where(x => x.Attribute("Name") != null)
                .GroupBy(x => (string)x.Attribute("Name")!).ToDictionary(x => x.Key, x => x.First().Value);
            if (data.GetValueOrDefault("AppName") != "Tarvis.App.exe") return null;
            string Field(string key, string pattern) => data.TryGetValue(key, out var value) && Regex.IsMatch(value, pattern) ? value : "не указано";
            string module = data.GetValueOrDefault("ModuleName", "");
            if (module is not ("Tarvis.App.exe" or "Microsoft.UI.Xaml.dll" or "combase.dll" or "KERNELBASE.dll" or "ntdll.dll" or "coreclr.dll" or "clr.dll")) module = "другой модуль";
            string timestamp = (string?)root.Descendants(ns + "TimeCreated").FirstOrDefault()?.Attribute("SystemTime") ?? "";
            string time = DateTimeOffset.TryParse(timestamp, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at)
                ? at.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss zzz", CultureInfo.InvariantCulture) : "не указано";
            return new(time, Field("AppVersion", @"\A[0-9.]{1,24}\z"), module, Field("ModuleVersion", @"\A[0-9.]{1,24}\z"),
                Field("ExceptionCode", @"\A(?:0x)?[0-9a-fA-F]{8}\z"), Field("FaultingOffset", @"\A(?:0x)?[0-9a-fA-F]{1,16}\z"));
        }
        catch (Exception error) when (error is XmlException or InvalidOperationException or ArgumentException) { return null; }
    }
}
