using Tarvis.Protocol;

namespace Tarvis.Core;

public sealed record ManagedUpdatePresentation(bool Required, bool Available, string Title, string Message)
{
    public static ManagedUpdatePresentation Create(Profile profile, RemoteAccessStatus? status)
    {
        // The server revision is informational. Only an explicit document
        // offers an update; allow_connect does not supply that document either.
        bool available = status is { UpdateDocument.Length: > 0 } && status.Revision >= profile.Revision;
        bool required = available || status == null && profile.PendingRevision > profile.Revision;
        if (available) return new(true, true, "Доступны новые настройки подключения",
            "Примените обновление перед следующим подключением. Действующий туннель не изменяется автоматически.");
        if (required) return new(true, false, "Нужно проверить настройки подключения",
            "Ранее сервис сообщал об обновлении. Проверьте доступ в разделе «Доступ и хеши», чтобы получить актуальные сведения и доступные действия.");
        return new(false, false, "Нет обновления подключения", "Сервис сейчас не предлагает новых настроек подключения.");
    }
}
