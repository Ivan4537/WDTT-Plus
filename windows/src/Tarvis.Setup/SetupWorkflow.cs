namespace Tarvis.Setup;

internal class SetupFailure(int code, string message) : Exception(message)
{
    internal int ExitCode { get; } = code;
}

internal readonly record struct SetupService(bool Exists, bool Running, bool Disabled);
internal sealed record SetupRequirements(bool Windows, int Build, bool X64,
    SetupService Installer, SetupService Filtering, string? WebViewVersion);

internal interface ISetupOperations
{
    SetupRequirements Inspect();
    string? ReadWebViewVersion();
    Task<int> InstallWebViewAsync();
    Task<int> RunApplicationInstallerAsync(string operation);
    Task VerifyApplicationAsync();
}

internal static class SetupWorkflow
{
    internal static string ValidatePackageName(string value)
    {
        // Treat Windows Installer metadata as a filename, never a path or an
        // alternate data stream. Keep validation identical on all test hosts.
        if (value.Length is < 5 or > 128 || !value.EndsWith(".msi", StringComparison.OrdinalIgnoreCase) ||
            value.Any(c => char.IsControl(c) || "/\\:\"<>|?*".Contains(c)) ||
            System.Text.RegularExpressions.Regex.IsMatch(value,
                @"^(?:CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[1-9\u00B9\u00B2\u00B3]|LPT[1-9\u00B9\u00B2\u00B3])(?:[ .]|$)",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant))
            throw new SetupFailure(1603, "Некорректное имя установленного MSI. Восстановите установочные данные TARVIS в параметрах Windows.");
        return value;
    }

    // Все используемые API контроллера/профиля доступны в этой ветке Evergreen.
    internal static readonly Version MinimumWebView = new(109, 0, 1518, 0);

    internal static bool HasWebView(string? value) => Version.TryParse(value, out var version) &&
        version.Revision >= 0 && version >= MinimumWebView;

    internal static void Validate(SetupRequirements value)
    {
        if (!value.Windows || value.Build < 17763 || !value.X64)
            throw new SetupFailure(1633, "Требуется Windows 10 версии 1809 или новее либо Windows 11 на процессоре x64. Этот пакет не подходит для x86 и ARM64.");
        if (!value.Installer.Exists || value.Installer.Disabled)
            throw new SetupFailure(1601, "Служба «Установщик Windows» отсутствует или отключена. Разрешите её запуск в службах Windows и повторите установку.");
        if (!value.Filtering.Exists || value.Filtering.Disabled || !value.Filtering.Running)
            throw new SetupFailure(1603, "Для VPN нужна работающая «Базовая служба фильтрации» (BFE). Запустите её в службах Windows и повторите установку. Настройки служб автоматически не изменяются.");
    }

    internal static async Task<int> RunAsync(string operation, ISetupOperations system, Action<string> progress)
    {
        if (operation is not ("install" or "repair" or "uninstall")) throw new ArgumentException(nameof(operation));
        bool reboot = false;
        if (operation != "uninstall")
        {
            progress("Проверяем требования Windows…");
            var requirements = system.Inspect(); Validate(requirements);
            if (!HasWebView(requirements.WebViewVersion))
            {
                progress("Подготавливаем Microsoft Edge WebView2 для встроенного входа и CAPTCHA…");
                int browserResult = await system.InstallWebViewAsync();
                CheckExit(browserResult, "Microsoft Edge WebView2");
                // Нулевой код процесса ещё не доказывает доступность среды нужному пользователю.
                if (!HasWebView(system.ReadWebViewVersion()))
                {
                    if (browserResult == 3010) throw new SetupFailure(3010, "Для завершения установки WebView2 нужна перезагрузка Windows. После перезагрузки запустите этот EXE ещё раз для установки TARVIS.");
                    throw new SetupFailure(1603, "Установщик WebView2 завершился, но среда браузера недоступна пользователю приложения. Проверьте ограничения Windows и повторите установку. Установка TARVIS не началась.");
                }
            }
            else progress("Microsoft Edge WebView2 уже установлен. Переустановка не требуется.");
        }
        progress(operation switch
        {
            "uninstall" => "Удаляем приложение и службу. Личные профили сохранятся…",
            "repair" => "Восстанавливаем файлы приложения и службы…",
            _ => "Устанавливаем файлы приложения и службу…"
        });
        int result = await system.RunApplicationInstallerAsync(operation);
        CheckExit(result, "TARVIS");
        if (operation != "uninstall" && result != 3010)
        {
            progress("Проверяем установленную службу и сетевой компонент…");
            await system.VerifyApplicationAsync();
        }
        return reboot ? 3010 : 0;

        void CheckExit(int code, string name)
        {
            if (code == 3010) { reboot = true; return; }
            if (code == 0) return;
            if (code == 1602) throw new SetupFailure(code, "Действие отменено. Его можно повторить, когда будете готовы.");
            if (code == 1618) throw new SetupFailure(code, "Уже выполняется другая установка. Дождитесь её завершения и повторите попытку.");
            throw new SetupFailure(code, $"Установщик {name} не завершил операцию. Код: {code}. Повторите попытку после устранения ошибки; автоматический повтор не запускается.");
        }
    }
}
