using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tarvis.Core;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private async Task CopyRoutingAsync()
    {
        if (!vaultAvailable) throw new ProfileEditException("Сначала загрузите сохранённые настройки подключений.");
        var before = ProfileEdits.Clone(profiles);
        int source = before.SelectedSlot;
        Tarvis.Protocol.RoutingOptions routing;
        try { routing = ReadRouting(); RoutingRules.Validate(routing); }
        catch (ArgumentException error)
        {
            throw new ProfileEditException(error.ParamName == "dns"
                ? "Проверьте DNS: укажите до четырёх адресов IPv4 через запятую или выберите готовый вариант."
                : "Проверьте правила VPN: используйте точные IPv4, CIDR, диапазоны или домены.",
                error.ParamName == "dns" ? "profile_dns" : "profile_rules");
        }
        var choices = Enumerable.Range(0, 3).Where(slot => slot != source).ToArray();
        var destination = new ComboBox { Header = "Скопировать в профиль", HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (int slot in choices) destination.Items.Add(before.Profiles[slot].DisplayName);
        destination.SelectedIndex = 0;
        Help(destination, "Заменить только правила VPN выбранного профиля: адреса, приложения, DNS и режимы их применения.");
        var panel = new StackPanel { Spacing = 16 };
        panel.Children.Add(InformationRows(("Из профиля", before.Profiles[source].DisplayName),
            ("Адреса и домены", routing.Rules.Length.ToString()), ("Приложения", routing.Applications.Paths.Length.ToString()),
            ("DNS", routing.Dns.Length == 0 ? "Из профиля WireGuard" : routing.Dns.Replace(",", " / "))));
        panel.Children.Add(destination);
        panel.Children.Add(Paragraph("Копируются текущие правила из этой формы, включая неактивные списки. В другом профиле они применятся при следующем подключении."));
        if (await Dialog("Скопировать правила VPN", panel, "Скопировать", preferredWidth: 620).ShowAsync() != ContentDialogResult.Primary) return;
        int target = choices[destination.SelectedIndex];
        var old = before.Profiles[target].Routing;
        if (RoutingProfileCopy.Equal(old, routing)) { ShowSuccess("В выбранном профиле уже такие же правила VPN."); return; }
        if (RoutingProfileCopy.NeedsConfirmation(old, routing) && !await ConfirmAsync("Заменить правила VPN?",
            $"В профиле «{before.Profiles[target].DisplayName}» уже есть собственные настройки. Его правила адресов, приложений и DNS будут заменены правилами из «{before.Profiles[source].DisplayName}».", "Заменить")) return;
        if (profiles.SelectedSlot != source || profiles.StorageRevision != before.StorageRevision) throw new ProfileConflictException();
        var candidate = RoutingProfileCopy.Create(before, source, target, routing);
        vault.Save(candidate); profiles = candidate;
        // Keep the source editor, including unrelated unsaved fields, intact.
        CancelAutomaticStartup(); ProfileFieldsChanged(); RefreshUiState();
        RecordJournalSuccess($"Правила VPN скопированы в профиль {target + 1}.");
        ShowSuccess($"Правила VPN скопированы в «{profiles.Profiles[target].DisplayName}». Они применятся при следующем подключении этого профиля.");
    }
}
