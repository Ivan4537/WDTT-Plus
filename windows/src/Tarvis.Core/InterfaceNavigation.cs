namespace Tarvis.Core;

// Presentation only: switching the interface never edits connection/server data.
public static class InterfaceNavigation
{
    public static bool InitialOwnerMode(int? saved, bool hasSavedServer) => saved switch
    {
        0 => false,
        1 => true,
        _ => hasSavedServer
    };

    public static bool CanManageServer(bool ownerMode, bool managedProfile) => ownerMode && !managedProfile;

    public static bool IsServerSection(string section) => section is
        "Мой сервер" or "Клиенты сервера" or "Профиль владельца" or "SSH-доступ" or
        "Резервные копии" or "Обслуживание" or "Установка сервера";

    public static string VisibleSection(string section, bool ownerMode, bool managedProfile, bool hasSavedServer)
    {
        bool owner = CanManageServer(ownerMode, managedProfile);
        if (IsServerSection(section) && !owner) return "Подключение";
        if (section == "Диагностика сервера" && !owner) return "Подключение";
        if (section == "Диагностика сервера" && !hasSavedServer) return "Приложение и устройство";
        if (!managedProfile && (section is "Доступ и хеши" or "Действия сервиса")) return "Подключение";
        return section;
    }
}
