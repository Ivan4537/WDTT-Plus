using Microsoft.UI.Xaml.Controls;
using Tarvis.Core;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private string serviceAccessCode = "";
    private void ShowServiceAccessFailure(LocalServiceAccessException error)
    {
        serviceAccessCode = error.Code;
        status.Text = LocalServiceAccess.Title(error.Code);
        notice.Text = LocalServiceAccess.Message(error.Code);
        if (notification != null) notification.Severity = InfoBarSeverity.Warning;
        RefreshUiState(serviceUnavailable: true);
    }
}
