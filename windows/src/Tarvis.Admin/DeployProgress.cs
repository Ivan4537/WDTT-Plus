using System.Text;

namespace Tarvis.Admin;

public sealed record DeployProgress(int Percent, string Message)
{
    public static DeployProgress? Stage(string stage) => stage switch
    {
        "connect" => new(3, "Подключение к серверу"),
        "verify" => new(8, "Проверка состояния и плана"),
        "backup" => new(15, "Создание резервной копии данных"),
        "upload" => new(25, "Передача файлов установки"),
        "safety" => new(45, "Сохранение полной копии установки"),
        "install" => new(60, "Установка файлов сервера"),
        "start" => new(75, "Проверка файлов и запуск службы"),
        "health" => new(85, "Проверка готовности TARVIS"),
        "commit" => new(94, "Подтверждение результата и сохранение копии"),
        "rollback" => new(0, "Восстановление прежнего состояния"),
        "complete" => new(100, "Установка завершена и проверена"),
        _ => null
    };
    public static void Report(IProgress<DeployProgress>? observer, string stage)
    {
        // A detached/failed UI observer must never interrupt a server transaction.
        try { if (Stage(stage) is { } value) observer?.Report(value); } catch { }
    }
}

public interface IDeployProgressSession : IDeploySession
{
    Task<string> RunWithProgressAsync(string script, bool mutating, IProgress<DeployProgress> observer, CancellationToken token);
}

public sealed class DeployProgressOutput(IProgress<DeployProgress> observer)
{
    private const string Prefix = "WDTT_DEPLOY_PROGRESS_V1|";
    private readonly StringBuilder line = new();
    private bool oversized;
    public void Append(ReadOnlySpan<byte> bytes)
    {
        foreach (byte b in bytes)
        {
            if (b == '\n')
            {
                string value = line.ToString().TrimEnd('\r');
                if (!oversized && value.StartsWith(Prefix, StringComparison.Ordinal)) DeployProgress.Report(observer, value[Prefix.Length..]);
                line.Clear(); oversized = false;
            }
            else if (line.Length < 96) line.Append((char)b);
            else oversized = true;
        }
    }
    public static string Result(string output) => string.Join('\n', output.Split('\n').Where(line =>
        !(line.StartsWith(Prefix, StringComparison.Ordinal) && DeployProgress.Stage(line[Prefix.Length..].TrimEnd('\r')) != null)));
}
