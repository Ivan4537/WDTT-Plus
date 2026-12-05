using Tarvis.Protocol;

namespace Tarvis.Core;

public enum ImportDestination { Connection, ManagedProfile, Client, ServerRestore, ProtectedFileRequired }

// Данные внешнего запуска остаются только в памяти интерфейса до явного действия.
public sealed class ImportDocument
{
    public string Content { get; }
    public ImportDestination Destination { get; }
    public string Section => Destination == ImportDestination.ServerRestore ? "Резервные копии" : "Импорт и экспорт";
    public string Action => Destination switch
    {
        ImportDestination.ServerRestore => "Восстановить сервер из файла",
        ImportDestination.Client => "Просмотреть запись клиента",
        ImportDestination.ProtectedFileRequired => "Показать требования к файлу",
        _ => "Импортировать подключение"
    };
    public string Description => Destination switch
    {
        ImportDestination.ServerRestore => "Подготовлена зашифрованная копия сервера. Выберите целевой сервер, введите пароль файла и просмотрите план. Открытие файла ничего на сервере не меняет.",
        ImportDestination.Client => "Подготовлена запись клиента сервера. Она содержит доступ клиента, но не адрес сервера для подключения.",
        ImportDestination.ProtectedFileRequired => "Открытый файл с данными сервера не импортируется. Нужен зашифрованный файл .wdtt с паролем.",
        ImportDestination.ManagedProfile => "Ссылка готова к получению профиля. Проверьте выбранный профиль и подтвердите импорт.",
        _ => "Файл или ссылка готовы к просмотру. Проверьте выбранный профиль и подтвердите импорт."
    };
    private ImportDocument(string content, ImportDestination destination) { Content = content; Destination = destination; }
    public static ImportDocument Parse(string value)
    {
        string trimmed = value.TrimStart();
        if (trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || trimmed.StartsWith("wdtt://return", StringComparison.OrdinalIgnoreCase))
            return new(RemoteDocuments.ActivationDocument(value).AbsoluteUri, ImportDestination.ManagedProfile);
        return new(value, TransferDocuments.Identify(value) switch
        {
            TransferKind.ServerBackup => ImportDestination.ServerRestore,
            TransferKind.Client => ImportDestination.Client,
            TransferKind.PlainServerBackup or TransferKind.PlainAdminSettings => ImportDestination.ProtectedFileRequired,
            _ => ImportDestination.Connection
        });
    }
    public override string ToString() => "ImportDocument [protected]";
}

public sealed record ServerImportTarget(int Slot, string Label, bool HasAccess)
{
    public static IReadOnlyList<ServerImportTarget> Choices(ProfileStore store)
    {
        store.Validate();
        return store.Profiles.Where(p => !p.Managed).Select(p => new ServerImportTarget(p.Slot,
            p.DisplayName + (p.Server is { } access ? $" · {access.Host}:{access.Port}" : " · настроить SSH-доступ"), p.Server != null)).ToArray();
    }
    public override string ToString() => Label;
}
