using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using Tarvis.Admin;
using Tarvis.Core;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private async Task ShowClientHistoryAsync()
    {
        var target = ServerTarget(); var selected = SelectedServerClient();
        var result = await ServerCallAsync(target, AdminOperation.Client("details", selected.Password));
        await ClientDialog("История устройств и трафик", ClientHistoryInformation(result.Client!, target)).ShowAsync();
    }
    private async Task ExportClientStateAsync()
    {
        var target = ServerTarget(); var selected = SelectedServerClient();
        if (!await ConfirmAsync("Экспортировать статистику и историю?", "Файл JSON содержит пароль клиента и сведения об устройствах. Он не зашифрован. Для переноса самого клиента сначала экспортируйте его запись в .wdtt; этот файл дополняет её статистикой и историей.", "Выбрать файл")) return;
        var picker = SavePicker("ClientHistory", "TARVIS-client-state");
        picker.FileTypeChoices.Add("Состояние клиента TARVIS", new List<string> { ".json" });
        var file = await WithFilePickerAsync(async () => await picker.PickSaveFileAsync()); if (file == null) return;
        var result = await ServerCallAsync(target, AdminOperation.Client("export-client-state", selected.Password));
        await LocalDocuments.WriteAsync(file.Path, result.ClientState!.Json, overwrite: true);
        ShowSuccess("Статистика и история клиента сохранены. Файл содержит пароль.");
    }
    private async Task ImportClientStateAsync()
    {
        var target = ServerTarget(); var selected = SelectedServerClient();
        var picker = OpenPicker("ClientHistory"); picker.FileTypeFilter.Add(".json");
        var file = await WithFilePickerAsync(async () => await picker.PickSingleFileAsync()); if (file == null) return;
        var state = AdminClientState.Parse(await LocalDocuments.ReadAsync(file.Path));
        if (state.Password != selected.Password) throw new ProfileEditException("Выбранный клиент имеет другой пароль. Сначала импортируйте соответствующую запись .wdtt.");
        var operation = AdminOperation.ImportClientState(state); operation.ValidateRequestSize(target.MainPassword);
        if (!await ConfirmAsync("Перенести статистику и историю?", $"Сервер: {target.Host}:{target.Port}\nПринято: {DataSize.Format(state.DownBytes)}; отправлено: {DataSize.Format(state.UpBytes)}; событий: {state.HistoryCount}.\nСервер принимает состояние только в пустую запись с тем же паролем. Текущая привязка устройства не переносится. Исходный сервер не изменяется.", "Импортировать")) return;
        await AfterServerMutationAsync(await ServerCallAsync(target, operation), target);
    }
    private async Task<AdminOwnerProfile> ReadOwnerAsync(ServerAccess target) => (await ServerCallAsync(target, AdminOperation.List())).Owner
        ?? throw new ProfileEditException("Сервер не вернул профиль владельца. Проверьте его версию.");
    private async Task ShowOwnerProfileAsync()
    {
        var target = ServerTarget(); var owner = await ReadOwnerAsync(target);
        await ClientDialog("Профиль владельца", OwnerInformation(owner, target)).ShowAsync();
    }
    private async Task ApplyOwnerProfileAsync()
    {
        var target = ServerTarget();
        // Capture the candidate store before the asynchronous read. Commit
        // retains this revision, so another UI/CLI cannot be overwritten.
        var current = ProfileEdits.Clone(profiles);
        var owner = await ReadOwnerAsync(target);
        await ShowOwnerImportAsync(current, owner);
    }
    private async Task ShowOwnerImportAsync(ProfileStore current, AdminOwnerProfile owner)
    {
        int slot = current.SelectedSlot; var target = current.Profiles[slot].Server!;
        var endpoint = new TextBox { Header = "Публичный адрес сервера", Text = target.Host, MaxLength = 253 };
        var count = WorkerSlider(owner.Workers is >= 9 and <= 108 && owner.Workers % 9 == 0 ? owner.Workers : current.Profiles[slot].Workers);
        var hashSet = new ComboBox { Header = "Набор VK-хешей", ItemsSource = new[] { "Основные", "Резервные" }, SelectedIndex = 0 };
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(InformationRows(("Локальный профиль", current.Profiles[slot].DisplayName), ("SSH-сервер", $"{target.Host}:{target.Port}")));
        panel.Children.Add(Paragraph("Получите параметры VPN из профиля владельца. Публичный адрес подключения может отличаться от адреса SSH."));
        panel.Children.Add(endpoint); panel.Children.Add(count); panel.Children.Add(hashSet);
        panel.Children.Add(Paragraph($"На сервере сохранено {owner.Workers} потоков на хеш. В Windows доступно от 9 до 108 с шагом 9."));
        string selectedHashes = "main";
        ProfileStore candidate = current;
        var dialog = ClientDialog("Применить профиль владельца", panel, "Проверить параметры");
        ValidateForm(dialog, () => {
            if (!double.IsFinite(count.Value) || count.Value != Math.Truncate(count.Value)) throw new ProfileEditException("Количество потоков должно быть целым числом.");
            selectedHashes = hashSet.SelectedIndex == 0 ? "main" : "secondary";
            candidate = owner.PrepareLocal(current, slot, endpoint.Text.Trim(), checked((int)count.Value), selectedHashes);
        });
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        var profile = candidate.Profiles[slot]; var connection = profile.Connection;
        var clean = new Redactor(new[] { target.Password, target.MainPassword, target.PrivateKey, target.Passphrase, owner.Hashes, owner.SecondaryHash }
            .Concat(owner.Hashes.Split(',')).Concat(owner.SecondaryHash.Split(',')));
        var preview = new StackPanel { Spacing = 16 };
        preview.Children.Add(InformationRows(("Локальный профиль", clean.Clean(profile.DisplayName)), ("Адрес сервера", connection.Host),
            ("Порты · DTLS / WG / локальный", $"{connection.DtlsPort} / {connection.WgPort} / {connection.LocalPort}"),
            ("Пароль", "Главный пароль владельца · скрыт"),
            ("VK-хеши", $"{(selectedHashes == "main" ? "Основной" : "Резервный")} набор · {connection.Hashes.Split(',', StringSplitOptions.RemoveEmptyEntries).Length} шт."),
            ("Потоков на хеш", $"{profile.Workers} · на сервере сохранено {owner.Workers}"),
            ("TURN TCP/TLS", profile.StreamOnly ? "Приоритет" : "Автоматический выбор"),
            ("SNI", clean.Clean(profile.Sni.Length == 0 ? "Автоматически" : profile.Sni)),
            ("DNS VPN", profile.Routing.Dns.Length == 0 ? "Из профиля WireGuard" : profile.Routing.Dns)));
        preview.Children.Add(InformationHeading("После применения"));
        preview.Children.Add(Paragraph("Новые параметры будут использованы после переподключения. Текущий туннель продолжит работу."));
        preview.Children.Add(Paragraph("SSH-доступ, режим VPN/прокси, параметры прокси и локальные правила сохранятся. DNS в режиме VPN защищён."));
        preview.Children.Add(Paragraph("Второй набор хешей останется на сервере. Автоматическое переключение между наборами в Windows не включается."));
        if (connection.Hashes.Length == 0) preview.Children.Add(Paragraph("Для подключения без ВК-хешей выберите режим «Без аккаунта»."));
        if (dirty) preview.Children.Add(Paragraph("Несохранённые изменения полей будут потеряны."));
        if (await ClientDialog("Заменить локальное подключение?", preview, "Применить профиль").ShowAsync() != ContentDialogResult.Primary) return;
        Commit(candidate); ClearPendingDocument();
        ShowSuccess("Профиль владельца применён к локальному подключению. Для использования новых настроек подключитесь заново.");
    }
    private async Task EditOwnerProfileAsync()
    {
        var target = ServerTarget(); var current = await ReadOwnerAsync(target);
        var values = current.Editable(); var fields = new Dictionary<string, TextBox>();
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(Paragraph($"Сервер: {target.Host}:{target.Port}\nСохранённые параметры подключения владельца. Главный пароль, устройства, клиентские записи и работающий туннель не меняются. Параметры применяются при последующем использовании профиля владельца."));
        foreach (var (key, label) in new[] { ("profile_name", "Название"), ("workers_per_hash", "Потоков на хеш: 1..128"), ("protocol", "Протокол: udp или tcp"),
            ("ports", "Порты: DTLS,WG,LOCAL"), ("listen_port", "Локальный порт: 1..65535"), ("sni", "SNI"),
            ("vpn_dns_selection", "DNS VPN: profile, custom, cloudflare, google, quad9, adguard, xbox, comss"), ("vpn_dns_custom", "Свои IPv4 DNS: до двух через запятую") })
        {
            var box = new TextBox { Header = label, Text = Convert.ToString(values[key], System.Globalization.CultureInfo.InvariantCulture), MaxLength = key == "profile_name" ? 48 : key == "vpn_dns_custom" ? 64 : 253 };
            fields.Add(key, box);
        }
        var protocols = new[] { "udp", "tcp" };
        var protocol = new ComboBox { Header = "Протокол транспорта", ItemsSource = protocols, SelectedItem = fields["protocol"].Text };
        var dnsValues = new[] { "profile", "custom", "cloudflare", "google", "quad9", "adguard", "xbox", "comss" };
        int originalDnsIndex = fields["vpn_dns_selection"].Text.Length == 0 ? 0 : Array.IndexOf(dnsValues, fields["vpn_dns_selection"].Text);
        var dns = new ComboBox { Header = "DNS профиля владельца" };
        var ownerDnsPresets = dnsValues.Select(key => VpnDnsPresets.All.Single(preset => preset.Key == key)).ToArray();
        string OwnerDnsHelp(int index)
        {
            var preset = ownerDnsPresets[index];
            string description = preset.Custom ? "Укажите один или два DNS IPv4 через запятую. URL DoH/DoT здесь не поддерживаются." : preset.Description;
            return description + (string.IsNullOrEmpty(preset.Addresses) ? "" : "\nАдреса: " + preset.Addresses.Replace(",", ", ")) +
                "\nСохраняется в профиле владельца на сервере; текущее подключение Windows не меняется.";
        }
        for (int index = 0; index < ownerDnsPresets.Length; index++)
        {
            var item = new ComboBoxItem { Content = index == 0 ? "Из профиля" : ownerDnsPresets[index].Title };
            Help(item, OwnerDnsHelp(index)); dns.Items.Add(item);
        }
        dns.SelectedIndex = originalDnsIndex;
        if (protocol.SelectedIndex < 0 || dns.SelectedIndex < 0) throw new ProfileEditException("Сервер вернул неподдерживаемый протокол или режим DNS. Профиль владельца не изменён.");
        void DnsVisibility()
        {
            fields["vpn_dns_custom"].Visibility = dns.SelectedIndex == 1 ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
            if (dns.SelectedIndex >= 0) Help(dns, OwnerDnsHelp(dns.SelectedIndex));
        }
        Help(fields["vpn_dns_custom"], OwnerDnsHelp(1));
        dns.SelectionChanged += (_, _) => DnsVisibility(); DnsVisibility();
        panel.Children.Add(FormSection("Название профиля", "Название для владельца сервера, не клиентская запись.", fields["profile_name"]));
        panel.Children.Add(FormSection("Транспорт и порты", "Это серверный профиль; изменения применятся при следующем использовании.", FormColumns(protocol, fields["workers_per_hash"]),
            fields["ports"], FormColumns(fields["listen_port"], fields["sni"])));
        var noDns = new CheckBox { Content = "Отключить DNS-перехват", IsChecked = current.NoDns };
        Help(noDns, "Настройка DNS-перехвата совместимых клиентов. В системном VPN Windows DNS остаётся защищённым независимо от этого параметра.");
        panel.Children.Add(FormSection("DNS профиля", "Настройки совместимых клиентов. DNS Windows в системном VPN остаётся защищённым. Свои адреса нужны только при выборе «Свои IPv4».", dns, fields["vpn_dns_custom"], noDns));
        var hashes = new SecretBox { Header = "Основные VK-хеши", Password = current.Hashes, MaxLength = 4096 };
        var secondary = new SecretBox { Header = "Резервные VK-хеши", Password = current.SecondaryHash, MaxLength = 4096 };
        Help(secondary, "Запасной набор хранится на сервере. В Windows выбирается вручную при применении профиля владельца.");
        panel.Children.Add(FormSection("VK-хеши владельца", "Основной и резервный наборы хранятся отдельно. Пустое поле очищает соответствующий набор после сохранения.", hashes,
            Details("Резервный набор · необязательно", secondary)));
        try
        {
            AdminOperation? operation = null;
            var dialog = ClientDialog("Изменить профиль владельца?", new ScrollViewer { Content = panel, MaxHeight = 520 }, "Сохранить на сервере");
            ValidateForm(dialog, () => {
            fields["protocol"].Text = protocols[protocol.SelectedIndex];
            fields["vpn_dns_selection"].Text = dns.SelectedIndex == originalDnsIndex ? Convert.ToString(values["vpn_dns_selection"], System.Globalization.CultureInfo.InvariantCulture) : dnsValues[dns.SelectedIndex];
            var changes = new Dictionary<string, object>();
            foreach (var (key, box) in fields)
            {
                object next = key == "workers_per_hash" ? MaintenanceNumber(box.Text, 1, 128, "Потоков на хеш") :
                    key == "listen_port" ? MaintenanceNumber(box.Text, 1, 65535, "Локальный порт") : box.Text;
                if (!Equals(next, values[key])) changes[key] = next;
            }
            if (noDns.IsChecked != current.NoDns) changes["no_dns"] = noDns.IsChecked == true;
            if (hashes.Password != current.Hashes) changes["vk_hashes"] = hashes.Password;
            if (secondary.Password != current.SecondaryHash) changes["secondary_vk_hash"] = secondary.Password;
            if (changes.Count == 0) { operation = null; return; }
            if (changes.ContainsKey("vpn_dns_selection") || changes.ContainsKey("vpn_dns_custom"))
            { changes["vpn_dns_selection"] = fields["vpn_dns_selection"].Text; changes["vpn_dns_custom"] = fields["vpn_dns_custom"].Text; }
            operation = AdminOperation.UpdateOwner(JsonSerializer.Serialize(changes));
            });
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            if (operation == null) { notice.Text = "Профиль владельца не изменён."; return; }
            await AfterServerMutationAsync(await ServerCallAsync(target, operation), target);
        }
        finally { hashes.Password = secondary.Password = ""; }
    }
}
