using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private async Task ShowQrAsync()
    {
        if (dirty) throw new ProfileEditException("Сначала сохраните или отмените изменения профиля.");
        var profile = profiles.Profiles[profiles.SelectedSlot];
        if (profile.Managed) throw new ProfileEditException("Управляемый профиль не экспортируется как обычное подключение.");
        string link = ProfileEdits.ExportConnection(profiles, profiles.SelectedSlot);
        await ShowConnectionQrAsync(link);
    }

    private async Task ShowConnectionQrAsync(string link)
    {
        _ = ConnectionLink.Parse(link, allowMissingHashes: true);
        using var artwork = await CreateQrArtworkAsync(link);
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(Paragraph("QR содержит пароль и VK-хеши. Показывайте его только получателю."));
        if (ConnectionLink.Parse(link, allowMissingHashes: true).Hashes.Length == 0)
            panel.Children.Add(Paragraph("В режиме «Без аккаунта» ВК-хеши не нужны. Получатель сможет подключиться после добавления профиля; другие режимы настраиваются отдельно."));
        var image = new Image(); SetQrArtwork(image, artwork);
        panel.Children.Add(QrPreview(image));
        var dialog = Dialog("QR-код подключения", new ScrollViewer { Content = panel, MaxHeight = 540, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }, "Сохранить изображение", preferredWidth: 520);
        dialog.CloseButtonText = "Закрыть"; dialog.DefaultButton = ContentDialogButton.Primary;
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        var picker = SavePicker("QrImages", "TARVIS-QR");
        picker.FileTypeChoices.Add("PNG · для приложений", new List<string> { ".png" });
        picker.FileTypeChoices.Add("SVG · для печати", new List<string> { ".svg" });
        var file = await WithFilePickerAsync(async () => await picker.PickSaveFileAsync()); if (file == null) return;
        if (Path.GetExtension(file.Path).Equals(".svg", StringComparison.OrdinalIgnoreCase))
            await LocalDocuments.WriteAsync(file.Path, artwork.Svg, overwrite: true);
        else if (Path.GetExtension(file.Path).Equals(".png", StringComparison.OrdinalIgnoreCase))
            await LocalDocuments.WriteBytesAsync(file.Path, artwork.Png, overwrite: true);
        else throw new ProfileEditException("Сохраните QR в PNG для приложений или в SVG для печати.");
        ShowSuccess("QR-код сохранён в выбранную папку.");
    }

    private async Task ImportQrAsync()
    {
        var picker = OpenPicker("QrImages");
        foreach (string extension in new[] { ".png", ".jpg", ".jpeg", ".bmp" }) picker.FileTypeFilter.Add(extension);
        var file = await WithFilePickerAsync(async () => await picker.PickSingleFileAsync()); if (file == null) return;
        if (Path.GetExtension(file.Path).Equals(".svg", StringComparison.OrdinalIgnoreCase))
            throw new ProfileEditException("SVG предназначен для печати. Для чтения QR выберите PNG, JPEG или BMP. При сохранении QR в TARVIS используйте PNG.");
        try { await ReadQrImageAsync(file.Path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        { throw new ProfileEditException("Не удалось открыть изображение QR. Выберите исправный файл PNG, JPEG или BMP."); }
    }

    private async Task ReadQrImageAsync(string path)
    {
        if (new FileInfo(path).Length > 16 * 1024 * 1024) throw new ProfileEditException("Изображение слишком большое (до 16 МиБ).");
        using var stream = File.OpenRead(path).AsRandomAccessStream();
        var decoder = await BitmapDecoder.CreateAsync(stream);
        if (decoder.PixelWidth > 4096 || decoder.PixelHeight > 4096) throw new ProfileEditException("Изображение слишком большое (до 4096×4096).");
        var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, new BitmapTransform(), ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage);
        byte[] pixels = data.DetachPixelData();
        try
        {
            string link;
            try { link = await Task.Run(() => TransferQr.Decode(pixels, checked((int)decoder.OrientedPixelWidth), checked((int)decoder.OrientedPixelHeight))); }
            catch (FormatException) { throw new ProfileEditException("В QR-коде нет корректной ссылки подключения WDTT."); }
            StageDocument(link); NavigateTo("Импорт и экспорт");
            notice.Text = "QR прочитан. Проверьте подключение и импортируйте его в выбранный профиль.";
        }
        finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(pixels); }
    }
}
