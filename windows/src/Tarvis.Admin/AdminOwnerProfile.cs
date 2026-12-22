using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Admin;

public sealed class AdminOwnerProfile
{
    public string Name { get; init; } = "";
    public string Hashes { get; init; } = "";
    public string SecondaryHash { get; init; } = "";
    public string Ports { get; init; } = "";
    public int Workers { get; init; }
    public string Protocol { get; init; } = "";
    public int ListenPort { get; init; }
    public string Sni { get; init; } = "";
    public bool NoDns { get; init; }
    public string DnsSelection { get; init; } = "";
    public string DnsCustom { get; init; } = "";
    public long UpdatedAt { get; init; }
    public int Devices { get; init; }
    public string Traffic { get; init; } = "";
    public string Describe(ServerAccess access) => AdminPresentation.CleanLines(new Redactor(new[] { access.Password, access.MainPassword, access.PrivateKey, access.Passphrase, Hashes, SecondaryHash }
        .Concat(Hashes.Split(',')).Concat(SecondaryHash.Split(','))),
        $"Профиль владельца: {Name}\nПотоков на хеш: {Workers}; протокол: {Protocol}\nПорты: {Ports}; локальный порт: {ListenPort}\nSNI: {Sni}; DNS-перехват: {(NoDns ? "выключен" : "включён")}\nDNS VPN: {DnsSelection}; свои адреса: {DnsCustom}\nОсновные хеши: {(Hashes.Length == 0 ? "нет" : "сохранены")}; резервные: {(SecondaryHash.Length == 0 ? "нет" : "сохранены")}\nУстройств владельца: {Devices}; обновлён: {AdminBackupStatus.Date(UpdatedAt)}\n{Traffic}");
    // Only editable fields. Device IDs, counters and owner credential never become a patch.
    public Dictionary<string, object> Editable() => new() {
        ["profile_name"] = Name, ["vk_hashes"] = Hashes, ["secondary_vk_hash"] = SecondaryHash,
        ["workers_per_hash"] = Workers, ["protocol"] = Protocol, ["ports"] = Ports,
        ["listen_port"] = ListenPort, ["sni"] = Sni, ["no_dns"] = NoDns,
        ["vpn_dns_selection"] = DnsSelection, ["vpn_dns_custom"] = DnsCustom
    };
    public static void ValidateLocalOptions(string host, int workers, string hashSet)
    {
        if (!ConnectionLink.ValidHost(host) || host != host.Trim())
            throw new ProfileEditException("Укажите публичный IPv4-адрес или домен VPN-сервера без URL и порта.");
        if (workers is < 9 or > 108 || workers % 9 != 0)
            throw new ProfileEditException("Выберите от 9 до 108 потоков, кратно 9.");
        if (hashSet is not ("main" or "secondary"))
            throw new ProfileEditException("Выберите основной или резервный набор VK-хешей.");
    }
    // A read-only server reply produces a detached local transaction. Retain
    // this slot's SSH access and Windows-only settings, without importing any
    // owner device bindings or converting the owner into a client record.
    public ProfileStore PrepareLocal(ProfileStore current, int slot, string host, int workers, string hashSet)
    {
        current.Validate(); ValidateLocalOptions(host, workers, hashSet);
        if (slot is < 0 or > 2 || current.Profiles[slot].Managed)
            throw new ProfileEditException("Профиль владельца можно применить только к обычному профилю.");
        var profile = ProfileEdits.Clone(current).Profiles[slot];
        var access = profile.Server ?? throw new ProfileEditException("Сначала сохраните SSH-доступ для этого профиля.");
        access.Validate();
        int[] ports = AdminOperation.Ports(Ports);
        string? hashes = VkHashes.Normalize(hashSet == "main" ? Hashes : SecondaryHash);
        if (hashes == null || hashes.Split(',', StringSplitOptions.RemoveEmptyEntries).Length > 4)
            throw new ProfileEditException("Выбранный набор должен содержать до четырёх корректных VK-хешей.");
        if (hashSet == "secondary" && hashes.Length == 0)
            throw new ProfileEditException("Резервный набор хешей на сервере пуст.");
        if (Protocol is not ("udp" or "tcp")) throw new ProfileEditException("Сервер вернул неподдерживаемый протокол профиля владельца.");
        if (Name.Length > 0) profile.Name = ConnectionLink.NormalizeName(Name);
        profile.Connection = new() { Host = host, Password = access.MainPassword, Hashes = hashes,
            DtlsPort = ports[0], WgPort = ports[1], LocalPort = ListenPort, Name = profile.Name };
        profile.Workers = workers; profile.StreamOnly = Protocol == "tcp"; profile.Sni = Sni;
        // Older servers omit these fields; omission retains the local DNS.
        if (DnsSelection.Length > 0) profile.Routing.Dns = DnsSelection switch {
            "profile" => "", "custom" => DnsCustom.Trim(),
            "cloudflare" => "1.1.1.1,1.0.0.1", "google" => "8.8.8.8,8.8.4.4",
            "quad9" => "9.9.9.9,149.112.112.112", "adguard" => "94.140.14.14,94.140.15.15",
            "xbox" => "111.88.96.54,111.88.96.55", "comss" => "83.220.169.155,212.109.195.93",
            _ => throw new ProfileEditException("Сервер вернул неизвестный режим DNS профиля владельца.")
        };
        return ProfileEdits.Replace(current, profile);
    }
    public string DescribeLocal(ProfileStore candidate, int slot, string hashSet)
    {
        var profile = candidate.Profiles[slot]; var access = profile.Server!; var c = profile.Connection;
        var redactor = new Redactor(new[] { access.Password, access.MainPassword, access.PrivateKey, access.Passphrase, Hashes, SecondaryHash }
            .Concat(Hashes.Split(',')).Concat(SecondaryHash.Split(',')));
        return AdminPresentation.CleanLines(redactor,
            $"Будет заменено подключение профиля {slot + 1}: «{profile.DisplayName}».\nСервер: {c.Host}; DTLS: {c.DtlsPort}; WG: {c.WgPort}; локальный порт: {c.LocalPort}.\nПароль: главный пароль владельца (скрыт).\nVK-хеши: {(hashSet == "main" ? "основной" : "резервный")} набор, {c.Hashes.Split(',', StringSplitOptions.RemoveEmptyEntries).Length} шт.\nПотоки: сохранено на сервере {Workers}; выбрано для Windows {profile.Workers}.\nTURN TCP/TLS: {(profile.StreamOnly ? "приоритет" : "автоматический выбор")}; SNI: {profile.Sni}.\nDNS: {(profile.Routing.Dns.Length == 0 ? "из профиля WireGuard" : profile.Routing.Dns)}.\nSSH-доступ, режим VPN/прокси, локальные правила маршрутизации и параметры прокси сохраняются.\nDNS Windows в VPN защищён независимо от Android-параметра No DNS.\nВторой набор хешей остаётся на сервере; автоматическое переключение между наборами здесь не включается.\nДействующее подключение продолжит работу. Новые параметры используются после ручного переподключения." +
            (c.Hashes.Length == 0 ? "\nВ режиме «Без аккаунта» ВК-хеши не нужны. Для других режимов добавьте свои ВК-хеши." : ""));
    }
    public override string ToString() => "AdminOwnerProfile [protected]";
}

public sealed partial class AdminReply
{
    public AdminOwnerProfile? Owner { get; private init; }
    private static AdminOwnerProfile? ReadOwner(JsonElement server)
    {
        if (server.ValueKind != JsonValueKind.Object || !server.TryGetProperty("admin_profile", out var profile)) return null;
        if (profile.ValueKind != JsonValueKind.Object) throw new InvalidDataException();
        int devices = 0;
        if (profile.TryGetProperty("device_ids", out var ids) && ids.ValueKind != JsonValueKind.Null)
        {
            if (ids.ValueKind != JsonValueKind.Array || ids.GetArrayLength() > 64 || ids.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.String || x.GetString()!.Length > 256)) throw new InvalidDataException();
            devices = ids.GetArrayLength();
        }
        string traffic = "Сведения о трафике владельца недоступны.";
        if (server.TryGetProperty("admin_traffic", out var periods))
        {
            // Reuse the same bounded period parser as the server/client view.
            using var wrapper = JsonDocument.Parse(JsonSerializer.Serialize(new { traffic = periods }));
            traffic = ReadTraffic(wrapper.RootElement, "Трафик владельца");
        }
        var result = new AdminOwnerProfile {
            Name = Text(profile, "profile_name", 48), Hashes = Text(profile, "vk_hashes", 4096), SecondaryHash = Text(profile, "secondary_vk_hash", 4096),
            Ports = Text(profile, "ports", 32), Workers = checked((int)Number(profile, "workers_per_hash")), Protocol = Text(profile, "protocol", 8),
            ListenPort = checked((int)Number(profile, "listen_port")), Sni = Text(profile, "sni", 253), NoDns = Bool(profile, "no_dns"),
            DnsSelection = Text(profile, "vpn_dns_selection", 32), DnsCustom = Text(profile, "vpn_dns_custom", 64),
            UpdatedAt = Number(profile, "updated_at"), Devices = devices, Traffic = traffic
        };
        _ = AdminOperation.Ports(result.Ports);
        if (result.Workers is < 1 or > 128 || result.ListenPort is < 1 or > 65535 || result.Protocol is not ("udp" or "tcp")) throw new InvalidDataException();
        return result;
    }
}

public sealed partial class AdminOperation
{
    public static AdminOperation UpdateOwner(string json)
    {
        if (json.Length > 16384) throw new ArgumentException();
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 4 });
        StateJson.Unique(doc.RootElement);
        if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new ArgumentException();
        var args = new List<string> { "update-admin-profile" };
        foreach (var field in doc.RootElement.EnumerateObject())
        {
            string flag = field.Name switch {
                "profile_name" => "profile-name", "vk_hashes" => "vk-hashes", "secondary_vk_hash" => "secondary-vk-hash",
                "workers_per_hash" => "workers", "protocol" => "protocol", "ports" => "ports", "listen_port" => "listen-port",
                "sni" => "sni", "no_dns" => "no-dns", "vpn_dns_selection" => "vpn-dns-selection", "vpn_dns_custom" => "vpn-dns-custom",
                _ => throw new ArgumentException()
            };
            string value;
            if (field.Name == "no_dns")
            {
                if (field.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw new ArgumentException();
                args.Add("--no-dns=" + (field.Value.GetBoolean() ? "true" : "false")); continue;
            }
            if (field.Name is "workers_per_hash" or "listen_port")
            {
                if (!field.Value.TryGetInt32(out int n) || n < 1 || n > (field.Name == "listen_port" ? 65535 : 128)) throw new ArgumentException();
                value = n.ToString(CultureInfo.InvariantCulture);
            }
            else
            {
                if (field.Value.ValueKind != JsonValueKind.String) throw new ArgumentException();
                value = field.Value.GetString()!;
                if (value.Any(char.IsControl)) throw new ArgumentException();
                switch (field.Name)
                {
                    case "vk_hashes": case "secondary_vk_hash":
                        if (value.Length > 4096) throw new ArgumentException(); value = VkHashes.Normalize(value) ?? throw new ArgumentException(); break;
                    case "profile_name": if (value.Length > 48) throw new ArgumentException(); break;
                    case "sni": if (value.Length > 253) throw new ArgumentException(); break;
                    case "ports": Ports(value); break;
                    case "protocol": if (value is not ("udp" or "tcp")) throw new ArgumentException(); break;
                    case "vpn_dns_selection": if (value is not ("profile" or "custom" or "cloudflare" or "google" or "quad9" or "adguard" or "xbox" or "comss")) throw new ArgumentException(); break;
                    case "vpn_dns_custom":
                        if (value.Length > 64) throw new ArgumentException();
                        var addresses = value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                        if (addresses.Length > 2 || addresses.Any(x => x.Split('.').Length != 4 || !IPAddress.TryParse(x, out var ip) || ip.AddressFamily != AddressFamily.InterNetwork)) throw new ArgumentException();
                        value = string.Join(',', addresses.Distinct()); break;
                }
            }
            args.Add("--" + flag); args.Add(value);
        }
        if (args.Count == 1) throw new ArgumentException();
        return new(true, args.ToArray());
    }
}
