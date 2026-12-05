using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tarvis.Core;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private readonly Dictionary<NavigationViewItem, bool> groupExpansionBeforeInvoke = [];
    private readonly Dictionary<NavigationViewItem, bool> settledGroupExpansion = [];
    private void WireNavigationGroup(NavigationViewItem group)
    {
        group.SelectsOnInvoked = false;
        settledGroupExpansion[group] = group.IsExpanded;
        group.RegisterPropertyChangedCallback(NavigationViewItem.IsExpandedProperty, (_, _) =>
        {
            if (group.IsExpanded) BringExpandedElementIntoView(group, () => group.IsExpanded);
            DispatcherQueue.TryEnqueue(() => settledGroupExpansion[group] = group.IsExpanded);
        });
        bool Header(object source)
        {
            for (var node = source as DependencyObject; node != null; node = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(node))
                if (node is NavigationViewItem item) return ReferenceEquals(item, group);
            return false;
        }
        group.AddHandler(UIElement.PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, e) =>
        { if (Header(e.OriginalSource)) groupExpansionBeforeInvoke[group] = group.IsExpanded; }), true);
        group.AddHandler(UIElement.KeyDownEvent, new Microsoft.UI.Xaml.Input.KeyEventHandler((_, e) =>
        { if (e.Key is Windows.System.VirtualKey.Enter or Windows.System.VirtualKey.Space && Header(e.OriginalSource)) groupExpansionBeforeInvoke[group] = group.IsExpanded; }), true);
    }
    private void InvokeNavigationGroup(NavigationViewItem group)
    {
        bool expanded = !(groupExpansionBeforeInvoke.Remove(group, out bool before) ? before : settledGroupExpansion.GetValueOrDefault(group, group.IsExpanded));
        // Finish after WinUI's built-in invocation/selection handlers. A
        // collapse must never navigate back through a helper that reopens it.
        DispatcherQueue.TryEnqueue(() =>
        {
            group.IsExpanded = expanded;
            if (expanded && group.Tag is string section) NavigateTo(section);
            else if (destinations.TryGetValue(currentSection, out var selected))
            {
                bool previous = navigating; navigating = true;
                try { navigation.SelectedItem = selected; group.IsExpanded = false; }
                finally { navigating = previous; }
            }
        });
    }
    private void RefreshProfileNavigation(bool managedProfile)
    {
        RefreshInterfaceModeNavigation(managedProfile);
        var presentation = (managedProfile, ownerInterface, profiles.Profiles[profiles.SelectedSlot].Server != null);
        if (navigationPresentation == presentation || connectionsNavigation == null || serverNavigation == null || routingNavigation == null || diagnosticsNavigation == null) return;
        navigationPresentation = presentation;
        bool owner = InterfaceNavigation.CanManageServer(ownerInterface, managedProfile);
        bool previous = navigating; navigating = true;
        try
        {
            serverNavigation.Visibility = owner ? Visibility.Visible : Visibility.Collapsed;
            if (!owner) serverNavigation.IsExpanded = false;
            connectionsNavigation.Content = managedProfile ? "Мой профиль" : "Подключения";
            Help(connectionsNavigation, managedProfile ? "Настройки подключения по выданной ссылке. Для включения VPN и следующего шага откройте «Подключение»." : "Настроить сохранённые подключения или добавить новое по ссылке, файлу либо вручную.");
            destinations["Доступ и хеши"].Visibility = managedProfile ? Visibility.Visible : Visibility.Collapsed;
            destinations["Диагностика сервера"].Visibility = owner && presentation.Item3 ? Visibility.Visible : Visibility.Collapsed;
            navigation.SelectedItem = destinations.GetValueOrDefault(currentSection);
        }
        finally { navigating = previous; }
        if (VisibleSection(currentSection) != currentSection)
            DispatcherQueue.TryEnqueue(() =>
            {
                string target = VisibleSection(currentSection);
                if (target != currentSection) NavigateTo(target);
            });
    }

    private string VisibleSection(string section)
    {
        var profile = profiles.Profiles[profiles.SelectedSlot];
        return InterfaceNavigation.VisibleSection(section, ownerInterface, profile.Managed, profile.Server != null);
    }
}
