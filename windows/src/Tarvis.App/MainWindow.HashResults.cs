using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private string hashCheckProfileIdentity = "";
    private static string VkHashContext(int slot, string hashes, bool authorized, string scope) =>
        VkAccountPolicy.Hash(slot + "|" + (VkHashes.Normalize(hashes) ?? "invalid") + "|" + authorized + "|" + scope);
    private bool CurrentHashResults()
    {
        var p = profiles.Profiles[profiles.SelectedSlot];
        string scope = p.VkAuthorized && p.VkAccountId.Length > 0 ? VkAccountPolicy.Scope(profiles, p.Slot) : "";
        return !p.VkTeams && hashCheckProfileIdentity == VkHashContext(p.Slot, p.Managed ? p.Connection.Hashes : hashes.Password, p.VkAuthorized, scope) &&
            snapshot?.Slot == p.Slot && HashCheckPresentation.HasResults(snapshot);
    }
    private void RenderHashCheckResults()
    {
        var checks = CurrentHashResults()
            ? snapshot!.HashChecks!.ToArray() : [];
        string key = string.Join('|', checks.Select(x => x.Index + ":" + x.State));
        hashCheckResults.Visibility = checks.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (key == hashCheckViewKey) return;
        hashCheckViewKey = key; hashCheckResults.Children.Clear();
        if (checks.Length == 0) return;
        int completed = checks.Count(x => x.State is not ("pending" or "checking"));
        hashCheckResults.Children.Add(InformationHeading(completed < checks.Length ? $"Обработано: {completed} из {checks.Length} · успешно {checks.Count(x => x.State == "ok")}" : "Результаты проверки"));
        foreach (var check in checks)
        {
            var row = (Grid)XamlReader.Load("""
                <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" Padding="10,8" ColumnSpacing="12" Background="{ThemeResource ControlFillColorSecondaryBrush}" CornerRadius="6">
                  <Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
                </Grid>
                """);
            var icon = OutlineIcon("", 16);
            icon.Glyph = check.State switch { "ok" => "\uE73E", "checking" => "\uE895", "pending" => "\uE895", "cancelled" => "\uE711", _ => "\uE7BA" };
            icon.VerticalAlignment = VerticalAlignment.Center;
            var name = Paragraph("ВК-хеш " + check.Index);
            var state = Paragraph(check.State == "network" ? "Не удалось связаться с ВК" : StatusText.Hash(check.State));
            state.HorizontalAlignment = HorizontalAlignment.Left;
            Grid.SetColumn(name, 1); Grid.SetColumn(state, 2);
            row.Children.Add(icon); row.Children.Add(name); row.Children.Add(state);
            Help(row, check.State == "network" ? "Сетевой сбой не означает, что ВК-хеш недействителен. В режиме с аккаунтом запросы ВК идут через прямую сеть компьютера." :
                check.State == "ok" ? "Связь с сервером звонков подтверждена. Передача через ваш VPN-сервер проверяется после подключения. Новые звонки не создавались." :
                "Результат относится к этому набору хешей и выбранному режиму ВК. После изменения или перезапуска приложения требуется новая проверка.");
            hashCheckResults.Children.Add(row);
        }
        if (checks.Any(x => x.State == "network")) hashCheckResults.Children.Add(new InfoBar
        {
            IsOpen = true, IsClosable = false, Severity = InfoBarSeverity.Warning,
            Title = "Часть хешей пока не проверена",
            Message = "ВК недоступен через текущее подключение. Это не означает, что хеши недействительны. Повторите проверку после восстановления доступа."
        });
    }
}
