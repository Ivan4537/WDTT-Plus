using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tarvis.Core;
using Tarvis.Platform;
using Tarvis.Protocol;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private readonly ToggleSwitch trustedWifiEnabled = new() { Header = "Останавливать VPN в выбранных Wi-Fi сетях", OnContent = "Включено", OffContent = "Выключено" };
    private readonly StackPanel trustedSsidControls = new() { Spacing = 12 };
    private readonly ContentControl trustedSsidContainer = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, IsTabStop = false };
    private readonly InfoBar trustedNetworkStatus = new() { IsOpen = true, IsClosable = false };
    private string? currentTrustedSsid;
    // The selection is model state; detached TextBox controls do not reliably
    // dispatch TextChanged. Keep the existing serialized editing contract.
    private string trustedSsids = "";
    private readonly TextBox trustedSsidSearch = new() { Header = "Поиск сетей", PlaceholderText = "Название Wi-Fi сети" };
    private readonly StackPanel trustedSsidChoices = new() { Spacing = 4 };
    private readonly TextBlock trustedSsidCount = Paragraph(""), trustedSsidHint = Paragraph("Нажмите «Найти сети» или добавьте название вручную.");
    private readonly TextBox trustedSsidManual = new() { Header = "Название сети · SSID", PlaceholderText = "Точное название, с учётом регистра", MaxLength = 32 };
    private readonly HashSet<string> trustedSsidCandidates = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CheckBox> trustedSsidChecks = new(StringComparer.Ordinal);
    private bool selectingSsid;
    private CancellationTokenSource? trustedResumeCancellation;
    private Guid blockedTrustedTicket;
    private DateTimeOffset trustedAttempted = DateTimeOffset.MinValue;

    private void WireTrustedWifi()
    {
        trustedWifiEnabled.Toggled += (_, _) => { RefreshTrustedPageState(); ProfileFieldsChanged(); };
        trustedSsidSearch.TextChanged += (_, _) => { if (!selectingSsid) RenderTrustedSsids(); };
    }
    private void LoadTrustedWifi(Profile profile)
    {
        trustedWifiEnabled.IsOn = profile.TrustedNetworks.Enabled;
        selectingSsid = true;
        try
        {
            trustedSsids = string.Join('\n', profile.TrustedNetworks.Ssids);
            trustedSsidCandidates.Clear(); trustedSsidSearch.Text = ""; trustedSsidManual.Text = "";
            trustedSsidHint.Text = "Нажмите «Найти сети» или добавьте название вручную.";
        }
        finally { selectingSsid = false; }
        RenderTrustedSsids();
    }
    private TrustedNetworkOptions ReadTrustedWifi() => new()
    {
        Enabled = trustedWifiEnabled.IsOn == true,
        Ssids = TrustedNetworks.ParseLines(trustedSsids)
    };
    private void AddTrustedWifiControls()
    {
        AddCard("Автоматическая остановка VPN", "При выходе из доверенной сети прежнее подключение восстанавливается. Ручное отключение отменяет восстановление.", trustedWifiEnabled, trustedNetworkStatus);
        trustedSsidControls.Children.Add(ActionButtons(Button("Найти сети", FindTrustedWifiAsync), Button("Добавить текущую сеть", AddCurrentTrustedWifiAsync)));
        trustedSsidControls.Children.Add(trustedSsidHint);
        trustedSsidControls.Children.Add(trustedSsidSearch); trustedSsidControls.Children.Add(trustedSsidCount);
        trustedSsidControls.Children.Add(new ScrollViewer { Content = trustedSsidChoices, MaxHeight = 320, Padding = new Thickness(0, 0, 20, 4), HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalContentAlignment = HorizontalAlignment.Stretch, IsVerticalScrollChainingEnabled = false });
        trustedSsidControls.Children.Add(Details("Добавить сеть по имени", trustedSsidManual, Button("Добавить в выбранные", () => { AddTrustedSsid(trustedSsidManual.Text); trustedSsidManual.Text = ""; return Task.CompletedTask; })));
        trustedSsidContainer.Content = trustedSsidControls;
        AddCard("Список доверенных сетей", "Выбранные сети сохраняются при выключении правила.", trustedSsidContainer);
        trustedNetworkStatus.Loaded += async (_, _) =>
        {
            currentTrustedSsid = await Task.Run(() =>
            {
                try { return TrustedWifi.ReadSsid(UnderlaySelector.Select()); }
                catch (Exception error) when (error is System.ComponentModel.Win32Exception or
                    System.Net.NetworkInformation.NetworkInformationException or InvalidDataException or InvalidOperationException)
                { return null; } // Passive display must tolerate a changing/unavailable route table.
            });
            if (!closing) { RenderTrustedSsids(); RefreshTrustedPageState(); }
        };
        Help(trustedWifiEnabled, "Правило действует в системном VPN после сохранения и нового подключения. В выбранной сети VPN полностью останавливается; прокси этим правилом не управляется.");
        RefreshTrustedPageState();
        body.Children.Add(Details("Условия работы",
            Paragraph("Настройки действуют после нового подключения в режиме VPN. Регистр и пробелы в SSID значимы. Если название сети недоступно, VPN продолжает работать. «Найти сети» читает список, который уже известен Windows. Геолокация и активное сканирование приложением не запрашиваются."),
            Paragraph("Доверие определяется названием сети: другое устройство может использовать такой же SSID. Добавляйте только сети, в которых готовы работать без VPN. Для управляемого профиля оставьте приложение открытым в трее либо запустите tarvisctl watch.")));
    }
    private void RenderTrustedSsids()
    {
        var selected = TrustedNetworks.ParseLines(trustedSsids).ToHashSet(StringComparer.Ordinal);
        trustedSsidCandidates.UnionWith(selected); trustedSsidChoices.Children.Clear(); trustedSsidChecks.Clear();
        string query = trustedSsidSearch.Text;
        foreach (string ssid in trustedSsidCandidates.OrderByDescending(selected.Contains).ThenBy(x => x, StringComparer.CurrentCulture))
        {
            if (!ssid.Contains(query, StringComparison.CurrentCultureIgnoreCase)) continue;
            var content = new StackPanel { Spacing = 3 };
            content.Children.Add(new TextBlock { Text = ssid, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            if (ssid == currentTrustedSsid) content.Children.Add(new TextBlock { Text = "Текущая сеть", FontSize = 12, Opacity = .7 });
            var check = new CheckBox { Content = content, Margin = new Thickness(0, 3, 0, 3), IsChecked = selected.Contains(ssid), HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch };
            void Change()
            {
                var names = TrustedNetworks.ParseLines(trustedSsids).ToList();
                if (check.IsChecked == true && !names.Contains(ssid, StringComparer.Ordinal)) names.Add(ssid);
                else if (check.IsChecked != true) names.Remove(ssid);
                trustedSsids = string.Join('\n', names);
                UpdateTrustedSsidCount(); RefreshTrustedPageState(); ProfileFieldsChanged();
            }
            check.Checked += (_, _) => Change(); check.Unchecked += (_, _) => Change();
            trustedSsidChecks.Add(ssid, check); trustedSsidChoices.Children.Add(check);
        }
        if (trustedSsidChecks.Count == 0) trustedSsidChoices.Children.Add(Paragraph(query.Length > 0 ? "Нет сетей с таким названием." : "Пока нет сетей для выбора."));
        UpdateTrustedSsidCount(); RefreshTrustedPageState();
    }
    private void RefreshTrustedPageState()
    {
        trustedSsidContainer.IsEnabled = trustedWifiEnabled.IsOn;
        bool selected = currentTrustedSsid != null && TrustedNetworks.ParseLines(trustedSsids).Contains(currentTrustedSsid, StringComparer.Ordinal);
        trustedNetworkStatus.Title = currentTrustedSsid == null ? "Текущая Wi-Fi сеть не определена" : "Текущая сеть · " + currentTrustedSsid;
        trustedNetworkStatus.Message = currentTrustedSsid == null ? "VPN продолжит работать, если название сети недоступно." : selected ? trustedWifiEnabled.IsOn ? "Выбрана как доверенная" : "Выбрана · правило выключено" : "Не входит в список доверенных";
        trustedNetworkStatus.Severity = selected && trustedWifiEnabled.IsOn ? InfoBarSeverity.Success : InfoBarSeverity.Informational;
    }
    private void UpdateTrustedSsidCount()
    {
        int count = TrustedNetworks.ParseLines(trustedSsids).Length;
        trustedSsidCount.Text = $"Выбрано: {count} из 32 · показано сетей: {trustedSsidChecks.Count}";
        foreach (var check in trustedSsidChecks.Values) check.IsEnabled = count < 32 || check.IsChecked == true;
    }
    private void AddTrustedSsid(string ssid)
    {
        if (!TrustedNetworks.ValidSsid(ssid)) throw new ProfileEditException("Введите точное название Wi-Fi сети: от 1 до 32 байт UTF-8, без перевода строки.");
        var value = ReadTrustedWifi();
        if (!value.Ssids.Contains(ssid, StringComparer.Ordinal))
        {
            if (value.Ssids.Length >= 32) throw new ProfileEditException("Можно выбрать до 32 доверенных SSID.");
            trustedSsids = string.Join('\n', value.Ssids.Append(ssid));
            RenderTrustedSsids(); ProfileFieldsChanged();
        }
        trustedSsidHint.Text = "Сеть выбрана. Сохраните профиль, чтобы применить изменения.";
    }
    private async Task FindTrustedWifiAsync()
    {
        var found = await Task.Run(WifiNetworkDiscovery.Read);
        currentTrustedSsid = await Task.Run(() => TrustedWifi.ReadSsid(UnderlaySelector.Select()));
        trustedSsidCandidates.UnionWith(found.Ssids); RenderTrustedSsids();
        trustedSsidHint.Text = found.Code switch
        {
            "ok" => $"В списке Windows найдено сетей: {found.Ssids.Count}. Отметьте доверенные сети галочками.",
            "no_adapter" => "Wi-Fi адаптер не найден. Сохранённые сети доступны; другую сеть можно добавить по имени.",
            "permission" => "Windows ограничила доступ к списку Wi-Fi. Подключите нужную сеть или добавьте её название вручную.",
            "empty" => "В списке Windows пока нет сетей. Обновите список Wi-Fi в Windows и повторите поиск или добавьте название вручную.",
            _ => "Список Wi-Fi недоступен. Сохранённые сети доступны; другую сеть можно добавить по имени."
        };
    }
    private async Task AddCurrentTrustedWifiAsync()
    {
        string? ssid = await Task.Run(() => TrustedWifi.ReadSsid(UnderlaySelector.Select()));
        if (ssid == null) throw new ProfileEditException("SSID активной физической Wi-Fi сети недоступен. Подключитесь к Wi-Fi или введите название вручную.");
        currentTrustedSsid = ssid;
        AddTrustedSsid(ssid);
        notice.Text = "Текущая Wi-Fi сеть добавлена в список. Сохраните профиль и подключитесь заново.";
    }
    private async Task RestoreTrustedIfNeededAsync()
    {
        if (busy || dirty || closing || exitPending || !vaultAvailable || snapshot is not { State: "trusted_resume_required" } value ||
            value.TrustedResumeTicket == Guid.Empty || value.TrustedResumeTicket == blockedTrustedTicket ||
            DateTimeOffset.UtcNow - trustedAttempted < TimeSpan.FromSeconds(30)) return;
        trustedAttempted = DateTimeOffset.UtcNow;
        await RunAsync(async () =>
        {
            using var cancellation = new CancellationTokenSource(); trustedResumeCancellation = cancellation;
            try
            {
                var result = await TrustedNetworkResume.RestoreAsync(value, vault, managed, connectionCommands.SendAsync, token: cancellation.Token);
                Update(result);
                if (!result.Ok && result.Code == "remote_management_active")
                {
                    blockedTrustedTicket = value.TrustedResumeTicket;
                    notice.Text = "Восстановление VPN может прервать RDP/WinRM. Для отдельного подтверждения нажмите «Подключить» у прежнего профиля.";
                }
                // Не перезаписываем поля, если пользователь начал редактировать их во время запроса.
                if (!dirty) { profiles = vault.Load(); RefreshProfiles(); }
            }
            catch (RemoteRequestException error)
            { if (error.Authoritative) blockedTrustedTicket = value.TrustedResumeTicket; throw; }
            finally { trustedResumeCancellation = null; }
        }, "Восстановить VPN после доверенной сети");
    }
}
