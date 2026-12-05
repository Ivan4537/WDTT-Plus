using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    // Windows 11 supplies the monoline Fluent font; Windows 10 uses its matching legacy glyphs.
    private static FontIcon OutlineIcon(string label, double size = 19)
    {
        var icon = new FontIcon { Glyph = IconGlyph(label), FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = size, IsTextScaleFactorEnabled = false };
        AutomationProperties.SetAccessibilityView(icon, AccessibilityView.Raw);
        return icon;
    }

    private static string IconGlyph(string label) => label switch
    {
        "Меню" => "\uE700",
        "Подключение" or "Данные подключения" => "\uE71B",
        "Подключения" or "Мой профиль" or "Профили" or "Параметры профиля" or "Сохранённые настройки подключений" or "Управление профилем" => "\uE77B",
        "Импорт и экспорт" or "Добавить подключение" or "С чего начать" or "Ссылка или файл подключения" or "Передать подключение" => "\uE8B5",
        "Доступ и хеши" => "\uE734",
        "Правила сети" or "Маршрутизация" or "Правила VPN" or "Правила выбранного профиля" => "\uE8AB",
        "Доверенные сети" or "Сеть" => "\uE701",
        "Мой сервер" or "Свой сервер" or "Сервер" or "Настройки сервера" => "\uE968",
        "Клиенты сервера" => "\uE716",
        "Профиль владельца" => "\uE8D7",
        "SSH-доступ" => "\uE756",
        "Резервные копии" or "Копии на сервере" => "\uE8B7",
        "Обслуживание" => "\uE90F",
        "Установка сервера" or "Установка и обновление" or "Обновления" => "\uE896",
        "Диагностика" or "Состояние подключения" or "Состояние и диагностика" or "Проверки и отчёты" => "\uE9D9",
        "Журнал" or "Журнал подключения" => "\uE8A5",
        "Параметры" => "\uE713",
        "Доступ" or "Активировать" => "\uE73E",
        "Деактивировать" => "\uE711",
        "Отвязать устройство" => "\uE8EA",
        "Перенос" => "\uE8B5",
        "Переименовать" => "\uE70F",
        "Изменить срок" => "\uE787",
        "Изменить пароль" or "Изменить VK-хеши" => "\uE8D7",
        "Изменить порты" => "\uE968",
        "Квота и скорость" or "Скорость и трафик" or "Замер скорости" => "\uE9D9",
        "История устройств и трафик" => "\uE81C",
        "Сведения о клиенте" => "\uE946",
        _ when label.StartsWith("Экспортировать") || label.StartsWith("Импортировать") => "\uE8B5",
        "Настройки" or "Оформление" => "\uE713",
        "О приложении" => "\uE946",
        "Дополнительное действие" => "\uEB51",
        "Режим работы" or "Режим выбранного профиля" or "Локальный прокси" or "Подключение к прокси" => "\uE774",
        _ when label.Contains("Удалить") || label.Contains("Очистить") => "\uE74D",
        _ when label.Contains("Копировать") => "\uE8C8",
        _ when label.Contains("Скачать") || label.Contains("Сохранить") => "\uE74E",
        _ when label.Contains("Обновить") || label.Contains("Восстанов") => "\uE72C",
        _ when label.Contains("Провер") => "\uE73E",
        _ => "\uE8A7",
    };

    private static Border IconTile(string label)
    {
        var tile = (Border)XamlReader.Load("<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Width='34' Height='34' CornerRadius='9' Background='{ThemeResource SystemFillColorAttentionBackgroundBrush}'/>");
        var icon = (FontIcon)XamlReader.Load($"<FontIcon xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Glyph='{IconGlyph(label)}' FontFamily='Segoe Fluent Icons, Segoe MDL2 Assets' FontSize='18' IsTextScaleFactorEnabled='False' Foreground='{{ThemeResource SystemFillColorAttentionBrush}}'/>");
        AutomationProperties.SetAccessibilityView(icon, AccessibilityView.Raw);
        tile.Child = icon;
        return tile;
    }
}
