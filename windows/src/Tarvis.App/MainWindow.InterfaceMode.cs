using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Tarvis.Core;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private const string InterfacePreferenceKey = "Software\\Tarvis\\Interface";
    private readonly DropDownButton interfaceModeNavigation = new();
    private readonly ContentControl interfaceModeIcon = new() { IsTabStop = false, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBlock interfaceModeLabel = new();
    private const string SharedServerInformation = "TARVIS — новое название приложения WDTT Plus для Windows. У обоих приложений общая серверная часть. Сервер можно обновлять через TARVIS: совместимость с WDTT Plus сохраняется.";
    private bool ownerInformationShown;
    private bool changingInterfaceMode;
    private bool ownerInterface;
    private bool OwnerInterface => InterfaceNavigation.CanManageServer(ownerInterface, profiles.Profiles[profiles.SelectedSlot].Managed);

    private void InitializeInterfaceMode()
    {
        int? saved = null;
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(InterfacePreferenceKey);
            saved = key?.GetValue("OwnerMode") as int?;
            ownerInformationShown = key?.GetValue("SharedServerInformationShown") is int shown && shown == 1;
        }
        catch { /* An unavailable display preference must not block the app. */ }
        ownerInterface = InterfaceNavigation.InitialOwnerMode(saved, profiles.Profiles.Any(p => !p.Managed && p.Server != null));
        if (saved is not (0 or 1)) SaveInterfaceMode(notify: false);
    }

    private void SaveInterfaceMode(bool notify)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(InterfacePreferenceKey);
            key.SetValue("OwnerMode", ownerInterface ? 1 : 0, Microsoft.Win32.RegistryValueKind.DWord);
        }
        catch
        {
            if (notify) notice.Text = "Режим интерфейса применён. Запомнить выбор для следующего запуска не удалось.";
        }
    }

    private DropDownButton BuildInterfaceModeNavigation()
    {
        ConfigureFooterButton(interfaceModeNavigation);
        interfaceModeNavigation.Content = FooterLabel(interfaceModeIcon, interfaceModeLabel);
        // Let Button.Flyout own pointer/keyboard invocation and light dismissal.
        // Creating a flyout from NavigationView.ItemInvoked races its overlay
        // on repeated clicks and leaves parts of the row with different behaviour.
        var menu = new MenuFlyout();
        var user = new RadioMenuFlyoutItem { Text = "Пользователь", GroupName = "InterfaceMode" };
        var owner = new RadioMenuFlyoutItem { Text = "Владелец сервера", GroupName = "InterfaceMode" };
        user.Click += async (_, _) => await SetInterfaceModeAsync(false);
        owner.Click += async (_, _) => await SetInterfaceModeAsync(true);
        Help(user, "Подключение, правила сети и диагностика приложения.");
        Help(owner, "Дополнительно показывает управление вашим Linux-сервером.");
        menu.Items.Add(user); menu.Items.Add(owner);
        menu.Opening += (_, _) => { user.IsChecked = !ownerInterface; owner.IsChecked = ownerInterface; };
        interfaceModeNavigation.Flyout = menu;
        Help(interfaceModeNavigation, "Выберите «Владелец сервера», чтобы показать SSH-доступ, клиентов, резервные копии и установку. Все параметры сохраняются при смене режима.");
        return interfaceModeNavigation;
    }

    private void RefreshInterfaceModeNavigation(bool managedProfile)
    {
        interfaceModeNavigation.Visibility = managedProfile ? Visibility.Collapsed : Visibility.Visible;
        interfaceModeNavigation.IsEnabled = !busy && !closing && !exitPending;
        if (managedProfile || !interfaceModeNavigation.IsEnabled) interfaceModeNavigation.Flyout?.Hide();
        string label = ownerInterface ? "Режим: Владелец сервера" : "Режим: Пользователь";
        if (interfaceModeLabel.Text == label) return;
        interfaceModeLabel.Text = label;
        interfaceModeIcon.Content = OutlineIcon(ownerInterface ? "Свой сервер" : "Параметры профиля");
        AutomationProperties.SetName(interfaceModeNavigation, label + ". Изменить режим интерфейса");
    }

    private async Task SetInterfaceModeAsync(bool owner)
    {
        if (busy || closing || exitPending || changingInterfaceMode || activeDialog != null || profiles.Profiles[profiles.SelectedSlot].Managed || ownerInterface == owner) return;
        if (owner && !ownerInformationShown)
        {
            changingInterfaceMode = true;
            interfaceModeNavigation.Flyout?.Hide();
            try
            {
                var information = Dialog("TARVIS и WDTT Plus", new InfoBar { IsOpen = true, IsClosable = false,
                    Severity = InfoBarSeverity.Informational, Message = SharedServerInformation }, preferredWidth: 520);
                information.CloseButtonText = "Понятно";
                await information.ShowAsync();
                ownerInformationShown = true;
                try
                {
                    using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(InterfacePreferenceKey);
                    key.SetValue("SharedServerInformationShown", 1, Microsoft.Win32.RegistryValueKind.DWord);
                }
                catch { /* The notice stays acknowledged for this application session. */ }
            }
            finally { changingInterfaceMode = false; }
            if (closing || exitPending || profiles.Profiles[profiles.SelectedSlot].Managed) return;
        }
        ownerInterface = owner;
        // Keep this separate from LoadProfile/SaveProfile: even unsaved editors
        // and cached server pages must survive a visibility-only change.
        SaveInterfaceMode(notify: true);
        RefreshUiState();
    }
}
