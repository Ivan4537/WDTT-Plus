using Microsoft.UI.Xaml.Controls;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private async Task OpenReleasesPageAsync()
    {
        if (!await Windows.System.Launcher.LaunchUriAsync(new Uri("https://github.com/Ivan4537/WDTT-Plus/releases")))
            throw new Tarvis.Core.ProfileEditException("Windows не удалось открыть страницу выпусков. Проверьте, выбран ли браузер по умолчанию, и повторите попытку.");
        notice.Text = "Страница выпусков передана браузеру.";
    }
    private void ShowSuccess(string message)
    {
        if (notification != null) notification.Severity = InfoBarSeverity.Success;
        notice.Text = message;
    }
}
