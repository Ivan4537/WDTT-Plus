using System.Text.Json;
using Tarvis.Protocol;

namespace Tarvis.Core;

public class ProfileEditException(string message, string code = "") : Exception(message)
{
    public string Code { get; } = code;
}

public sealed class ProfileConflictException() : ProfileEditException(
    "Настройки подключений изменились вне этого окна. Ваши правки остались в форме. Нажмите «Загрузить сохранённые настройки», чтобы прочитать последние данные с компьютера. Перед заменой ваших правок появится подтверждение.");

public static class ProfileEdits
{
    // Static reasons for persisted diagnostics, without field contents.
    public static string? FailureReason(string? code) => code switch
    {
        "profile_host" => "Проверьте адрес сервера: нужен IPv4-адрес или доменное имя без URL и порта.",
        "profile_password" => "Проверьте формат пароля подключения: длину и допустимые символы.",
        "profile_hashes" => "Проверьте VK-хеши подключения: допустимо до четырёх корректных хешей или ссылок звонков.",
        "profile_ports" => "Проверьте номера портов и отсутствие конфликтующих локальных портов.",
        "profile_workers" => "Проверьте количество потоков и лимит профиля.",
        "profile_mode" => "Выберите режим VPN или прокси.",
        "profile_transport" => "Проверьте параметры транспорта и TLS SNI.",
        "profile_proxy" => "Проверьте настройки прокси, сеть и данные входа.",
        "profile_dns" => "Проверьте адреса DNS в правилах VPN.",
        "profile_rules" or "profile_routing" => "Проверьте адресные правила и приложения в правилах VPN.",
        "profile_trusted_networks" => "Проверьте список доверенных Wi-Fi сетей.",
        "server_access" => "Для действия нужен сохранённый SSH-доступ к серверу.",
        "import_link" => "Ссылка подключения не прошла проверку. Получите полную ссылку у владельца сервера или сервиса.",
        "service_unavailable" => "Служба подключения недоступна. Проверьте её состояние или восстановите приложение установщиком.",
        "probe_not_ready" => "Для проверки требуется готовое подключение VPN или прокси.",
        "hash_check_busy" => "Проверка VK-хешей уже выполняется. Дождитесь её завершения.",
        _ => null
    };

    public static ProfileStore Copy(ProfileStore store, int source, int destination)
    {
        store.Validate();
        if (source is < 0 or > 2 || destination is < 0 or > 2 || source == destination) throw new ProfileEditException("Выберите разные профили.");
        var profile = Clone(store).Profiles[source];
        if (profile.Managed) throw new ProfileEditException("Управляемый профиль нельзя копировать обычным способом.");
        return Replace(store, new Profile { Slot = destination, Name = profile.Name, Connection = profile.Connection,
            Workers = profile.Workers, ProxyPort = profile.ProxyPort, Mode = profile.Mode, StreamOnly = profile.StreamOnly,
            Sni = profile.Sni, VkTeams = profile.VkTeams, TeamsProfileId = Guid.NewGuid().ToString("D"), Options = profile.Options, Routing = profile.Routing, TrustedNetworks = profile.TrustedNetworks });
    }
    public static ProfileStore Clear(ProfileStore store, int slot) => Replace(store, Profile.Empty(slot));
    public static ProfileStore ReplaceManagedLocal(ProfileStore store, Profile draft)
    {
        store.Validate();
        if (draft.Slot is < 0 or > 2 || !store.Profiles[draft.Slot].Managed) throw new ProfileEditException("Выберите управляемый профиль.");
        var candidate = Clone(store); var p = candidate.Profiles[draft.Slot];
        p.Workers = draft.Workers; p.ProxyPort = draft.ProxyPort; p.Mode = draft.Mode;
        p.StreamOnly = draft.StreamOnly; p.Sni = draft.Sni; p.Options = JsonSerializer.Deserialize<RuntimeOptions>(JsonSerializer.Serialize(draft.Options))!;
        p.Routing = JsonSerializer.Deserialize<RoutingOptions>(JsonSerializer.Serialize(draft.Routing))!;
        p.TrustedNetworks = JsonSerializer.Deserialize<TrustedNetworkOptions>(JsonSerializer.Serialize(draft.TrustedNetworks))!;
        p.VkTeams = draft.VkTeams; p.TeamsProfileId = draft.TeamsProfileId; p.VkAccountNoticeShown = draft.VkAccountNoticeShown;
        p.VkAuthorized = draft.VkAuthorized;
        p.VkPowerWarningShown = draft.VkPowerWarningShown;
        p.VkAccountId = draft.VkAccountId;
        ValidateDraft(p); return candidate;
    }
    public static ProfileStore Clone(ProfileStore value) => JsonSerializer.Deserialize<ProfileStore>(JsonSerializer.Serialize(value))!;

    public static ProfileStore SelectVkMode(ProfileStore store, int mode)
    {
        store.Validate();
        if (mode is < 0 or > 2) throw new ProfileEditException("Выберите режим ВК.");
        var candidate = Clone(store); var p = candidate.Profiles[candidate.SelectedSlot];
        // A mode is a connection preference. Account/browser ownership and
        // their persisted sessions survive switching away and back.
        p.VkTeams = mode == 0; p.VkAuthorized = mode == 1;
        if (p.TeamsProfileId.Length == 0) p.TeamsProfileId = Guid.NewGuid().ToString("D");
        if (p.VkAuthorized)
        {
            p.VkAccountNoticeShown = true;
            if (p.VkAccountId.Length == 0) p.VkAccountId = Guid.NewGuid().ToString("D");
        }
        candidate.Validate(); return candidate;
    }

    // Return a detached candidate. The caller replaces its in-memory store only
    // after the vault has atomically persisted it; Cancel/write failures are inert.
    public static ProfileStore Replace(ProfileStore current, Profile replacement)
    {
        current.Validate();
        if (replacement.Slot is < 0 or > 2) throw new ProfileEditException("Выберите профиль.");
        if (current.Profiles[replacement.Slot].Managed || replacement.Managed)
            throw new ProfileEditException("Этот профиль обновляется через свой сервис. Обычный импорт и редактирование недоступны.");
        ValidateDraft(replacement);
        var candidate = Clone(current);
        // Clone caller-owned data as well, so a pending dialog cannot change it.
        candidate.Profiles[replacement.Slot] = JsonSerializer.Deserialize<Profile>(JsonSerializer.Serialize(replacement))!;
        var previous = current.Profiles[replacement.Slot].Connection;
        if (previous.Host != replacement.Connection.Host || previous.Password != replacement.Connection.Password)
        {
            candidate.Profiles[replacement.Slot].BrowserId = "";
        }
        candidate.Profiles[replacement.Slot].Name = ConnectionLink.NormalizeName(replacement.Name);
        candidate.Profiles[replacement.Slot].Connection.Hashes = VkHashes.Normalize(replacement.Connection.Hashes)!;
        return candidate;
    }

    public static ProfileStore ImportConnection(ProfileStore current, int slot, ConnectionSettings connection)
    {
        // Replacing a connection starts with normal local defaults, never stale
        // transport flags or capabilities from the previous server.
        var profile = new Profile { Slot = slot, Name = connection.Name, Connection = connection, VkTeams = true, TeamsProfileId = Guid.NewGuid().ToString("D") };
        if (connection.MaxWorkers > 0) profile.Workers = Math.Min(profile.Workers, connection.MaxWorkers);
        return Replace(current, profile);
    }

    public static string ExportConnection(ProfileStore current, int slot)
    {
        current.Validate();
        var profile = current.Profiles[slot];
        if (profile.Managed) throw new ProfileEditException("Этот профиль нельзя передать обычной ссылкой.");
        ValidateDraft(profile);
        var connection = Clone(current).Profiles[slot].Connection;
        connection.Name = profile.Name == $"VPN {slot + 1}" ? "" : profile.Name;
        if (!ConnectionLink.ValidHost(connection.Host) || string.IsNullOrWhiteSpace(connection.Password))
            throw new ProfileEditException("Для передачи заполните адрес сервера и пароль подключения.");
        if (connection.Password != connection.Password.Trim())
            throw new ProfileEditException("Пароль с пробелами в начале или конце нельзя передать обычной ссылкой без изменения. Используйте ручной перенос.");
        return ConnectionLink.Build(connection);
    }

    public static void ValidateDraft(Profile value)
    {
        value.Server?.Validate();
        var c = value.Connection;
        if (c.Host.Length > 0 && !ConnectionLink.ValidHost(c.Host)) throw new ProfileEditException("Укажите IPv4-адрес или доменное имя сервера без URL и порта.", "profile_host");
        if (c.Password.Length > 1024 || c.Password.Any(char.IsControl) || c.Password.Contains('|')) throw new ProfileEditException("Пароль подключения содержит недопустимые символы или слишком длинный.", "profile_password");
        string? hashes = VkHashes.Normalize(c.Hashes);
        if (hashes == null || hashes.Split(',', StringSplitOptions.RemoveEmptyEntries).Length > 4) throw new ProfileEditException("Укажите до четырёх корректных VK-хешей или ссылок звонков.", "profile_hashes");
        if (c.DtlsPort is < 1 or > 65535 || c.WgPort is < 1 or > 65535 || c.LocalPort is < 1 or > 65535 || value.ProxyPort is < 1024 or > 65535)
            throw new ProfileEditException("Порты должны быть от 1 до 65535; порт прокси — от 1024.", "profile_ports");
        if (value.Workers is < 9 or > 108 || value.Workers % 9 != 0 || c.MaxWorkers != 0 &&
            (c.MaxWorkers is < 9 or > 108 || c.MaxWorkers % 9 != 0 || value.Workers > c.MaxWorkers))
            throw new ProfileEditException("Количество потоков должно быть кратно 9 и не превышать лимит профиля.", "profile_workers");
        if (value.Mode is not ("vpn" or "auto" or "socks5" or "http")) throw new ProfileEditException("Выберите режим VPN или прокси.", "profile_mode");
        if (value.Sni.Length > 253 || value.Sni.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-')))
            throw new ProfileEditException("Проверьте TLS SNI.", "profile_transport");
        if (value.ProxyPort == c.LocalPort) throw new ProfileEditException("Порты прокси и локального транспорта должны различаться.", "profile_ports");
        if (value.Mode != "vpn" && ProxyNetworking.IncludesLan(value.Options.ProxyAccess) &&
            (!value.Options.ProxyAuthentication || value.Options.ProxyUsername.Length == 0 || value.Options.ProxyPassword.Length < 12 || value.Options.ProxyInterface.Length == 0))
            throw new ProfileEditException("Для сетевого прокси выберите сеть, укажите логин и пароль не короче 12 символов.", "profile_proxy");
        try { RuntimeSettings.Validate(value.Options, requireProxyAuthentication: value.Mode != "vpn"); }
        catch (ArgumentException) { throw new ProfileEditException("Проверьте настройки транспорта и прокси. Логин и пароль прокси — от 1 до 255 байт UTF-8, без управляющих символов; логин — без двоеточия.", "profile_proxy"); }
        try { RoutingRules.Validate(value.Routing); }
        catch (ArgumentException error) { throw new ProfileEditException(error.ParamName == "dns" ? "Некорректный DNS. Укажите до четырёх адресов IPv4 через запятую или выберите готовый вариант." : "Некорректные правила VPN. Укажите точные IPv4, CIDR, диапазоны или домены: до 128 правил и 12 000 символов.", error.ParamName == "dns" ? "profile_dns" : "profile_rules"); }
        try { TrustedNetworks.Validate(value.TrustedNetworks); }
        catch (ArgumentException) { throw new ProfileEditException("Укажите до 32 разных SSID: каждый от 1 до 32 байт UTF-8, без управляющих символов. Регистр и пробелы имеют значение.", "profile_trusted_networks"); }
    }
}
