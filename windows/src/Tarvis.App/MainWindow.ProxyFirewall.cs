using Microsoft.UI.Xaml.Controls;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private async Task ShowProxyFirewallAsync()
    {
        int slot = profiles.SelectedSlot;
        string binding = profiles.Profiles[slot].Binding;
        var current = snapshot;
        bool ready = uiServiceAvailable && current is { State: "proxy_ready" } && current.Slot == slot && ProxyNetworking.IncludesLan(current.ProxyAccess);
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(Paragraph("Устройство должно быть в выбранной сети. Проверьте адрес, порт и пароль прокси; изоляция клиентов в настройках роутера может мешать подключению."));
        panel.Children.Add(Paragraph("TARVIS автоматически добавляет временные правила брандмауэра Windows для выбранной сети и удаляет их при остановке прокси. Их можно добавить повторно."));
        panel.Children.Add(Paragraph("Если сеть защищает антивирус или другой брандмауэр, разрешите в нём входящие подключения для tarvis-client.exe из папки TARVIS\\service. Правила Windows не отменяют его ограничения."));
        var dialog = Dialog("Доступ к сетевому прокси", panel, ready ? "Повторить добавление" : "Повторить подключение", preferredWidth: 620);
        dialog.SecondaryButtonText = "Безопасность Windows";
        var result = await dialog.ShowAsync();
        if (closing || exitPending) return;
        if (result == ContentDialogResult.Secondary)
        {
            if (!await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:windowsdefender")))
                throw new ProfileEditException("Не удалось открыть «Безопасность Windows». Откройте «Брандмауэр и защита сети» в параметрах Windows вручную.");
            return;
        }
        if (result != ContentDialogResult.Primary || profiles.SelectedSlot != slot || profiles.Profiles[slot].Binding != binding) return;
        if (!ready)
        {
            await ConnectAsync(current is { InstanceId: var id } && id != Guid.Empty ? new(id, current.Generation) : null);
            return;
        }
        var reply = await client.CallAsync(new() { Operation = "proxy_firewall_retry", ExpectedRuntime = new(current!.InstanceId, current.Generation) });
        Update(reply);
        if (reply.Ok)
        {
            notice.Text = "Правила брандмауэра Windows добавлены. Повторите подключение на устройстве. Ограничения антивируса или роутера проверяются отдельно.";
            if (notification != null) notification.Severity = InfoBarSeverity.Success;
        }
        else if (reply.Code == "runtime_changed")
            throw new ProfileEditException("Прокси остановился или изменился. Откройте параметры действующего подключения и повторите действие.");
    }
}
