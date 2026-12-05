using Microsoft.Windows.Storage.Pickers;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private int openFilePickers;
    private bool WaitingForUserInput => activeDialog != null || openFilePickers > 0;

    private async Task<T> WithFilePickerAsync<T>(Func<Task<T>> pick)
    {
        openFilePickers++;
        SetBusyVisual(busy); RefreshUiState();
        try { return await pick(); }
        finally { openFilePickers--; SetBusyVisual(busy); RefreshUiState(); }
    }

    // The shell persists the last folder for each purpose and user. Keep these
    // identifiers stable across releases and independent of profile secrets.
    // SuggestedStartLocation is the first-use fallback, not a forced folder.
    private FileSavePicker SavePicker(string purpose, string name) => new(AppWindow.Id)
    {
        SuggestedFileName = name,
        SuggestedStartLocation = PickerLocationId.Desktop,
        SettingsIdentifier = "Tarvis.Save." + purpose
    };

    private FileOpenPicker OpenPicker(string purpose) => new(AppWindow.Id)
    {
        SuggestedStartLocation = PickerLocationId.Downloads,
        SettingsIdentifier = "Tarvis.Open." + purpose
    };
}
