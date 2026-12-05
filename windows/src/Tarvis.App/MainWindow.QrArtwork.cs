using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Tarvis.Core;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private sealed class QrArtwork(byte[] png, string svg, BitmapImage source, double aspect) : IDisposable
    {
        public byte[] Png { get; } = png;
        public string Svg { get; private set; } = svg;
        public BitmapImage Source { get; } = source;
        public double Aspect { get; } = aspect;
        public void Dispose() { CryptographicOperations.ZeroMemory(Png); Svg = ""; }
    }

    private static FrameworkElement QrPreview(Image image) => new Border
    {
        Padding = new Thickness(12), CornerRadius = new CornerRadius(8),
        HorizontalAlignment = HorizontalAlignment.Center,
        Background = new SolidColorBrush(Microsoft.UI.Colors.White), Child = image
    };

    private static void SetQrArtwork(Image image, QrArtwork artwork)
    {
        image.Width = 280; image.Height = 280 * artwork.Aspect;
        image.Stretch = Stretch.Uniform; image.Source = artwork.Source;
        image.HorizontalAlignment = HorizontalAlignment.Center;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(image, "QR-код TARVIS");
    }

    private static async Task<QrArtwork> CreateQrArtworkAsync(string text)
    {
        if (System.Text.Encoding.UTF8.GetByteCount(text) is < 1 or > 2300)
            throw new ProfileEditException("Ссылка слишком длинная для QR-кода. Скопируйте ссылку или используйте реквизиты для ручной настройки.");
        using var iconStream = new InMemoryRandomAccessStream();
        await iconStream.WriteAsync(TransferQr.LauncherIconBytes().AsBuffer()); iconStream.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(iconStream);
        var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight,
            new BitmapTransform { ScaledWidth = 192, ScaledHeight = 192 }, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
        byte[] icon = data.DetachPixelData();
        BrandedQr raster;
        try { raster = await Task.Run(() => BrandedQr.Create(text, icon, 192, 192)); }
        finally { CryptographicOperations.ZeroMemory(icon); }
        byte[]? png = null;
        try
        {
            string svg = raster.CreateSvg();
            using var stream = new InMemoryRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)raster.Width, (uint)raster.Height, 96, 96, raster.Pixels);
            await encoder.FlushAsync();
            png = new byte[checked((int)stream.Size)];
            using (var reader = new DataReader(stream.GetInputStreamAt(0)))
            {
                if (await reader.LoadAsync((uint)png.Length) != png.Length) throw new IOException();
                reader.ReadBytes(png);
            }
            stream.Seek(0);
            var source = new BitmapImage(); await source.SetSourceAsync(stream);
            return new(png, svg, source, (double)raster.Height / raster.Width);
        }
        catch { if (png != null) CryptographicOperations.ZeroMemory(png); throw; }
        finally { CryptographicOperations.ZeroMemory(raster.Pixels); }
    }
}
