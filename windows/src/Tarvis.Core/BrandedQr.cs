using System.Globalization;
using System.Text;
using ZXing;
using ZXing.Common;
using ZXing.QrCode;
using ZXing.QrCode.Internal;

namespace Tarvis.Core;

// One renderer for connection/proxy previews and exported images. Branding is
// accepted only after decoding the complete raster back to the original text.
public sealed class BrandedQr
{
    private readonly BitMatrix matrix;
    private readonly int scale, logoLeft, logoTop, logoSize;
    public byte[] Pixels { get; }
    public int Width { get; }
    public int Height { get; }
    public bool CenteredLogo { get; }

    private BrandedQr(BitMatrix matrix, byte[] logo, int logoWidth, int logoHeight, bool centered)
    {
        this.matrix = matrix;
        scale = Math.Max(1, 900 / matrix.Width);
        Width = matrix.Width * scale;
        int footer = centered ? 0 : (int)Math.Ceiling(Width * .13);
        Height = Width + footer; CenteredLogo = centered;
        Pixels = new byte[checked(Width * Height * 4)]; Array.Fill(Pixels, (byte)255);
        for (int y = 0; y < matrix.Height; y++) for (int x = 0; x < matrix.Width; x++)
            if (matrix[x, y])
                for (int dy = 0; dy < scale; dy++) for (int dx = 0; dx < scale; dx++)
                {
                    int pixel = ((y * scale + dy) * Width + x * scale + dx) * 4;
                    Pixels[pixel] = Pixels[pixel + 1] = Pixels[pixel + 2] = 0;
                }
        logoSize = Math.Max(12, (int)(centered ? Width * .075 : footer * .56));
        logoLeft = (Width - logoSize) / 2;
        logoTop = centered ? (Width - logoSize) / 2 : Width + (footer - logoSize) / 2;
        double centerX = logoLeft + logoSize / 2.0, centerY = logoTop + logoSize / 2.0;
        // The white plate contains the complete square image, including transparent
        // corners. A circular crop would cut off the dragon's head and tail.
        double plateRadius = logoSize * .74;
        for (int y = Math.Max(0, (int)(centerY - plateRadius)); y < Math.Min(Height, centerY + plateRadius + 1); y++)
            for (int x = Math.Max(0, (int)(centerX - plateRadius)); x < Math.Min(Width, centerX + plateRadius + 1); x++)
            {
                double radius = Math.Sqrt(Math.Pow(x + .5 - centerX, 2) + Math.Pow(y + .5 - centerY, 2));
                if (radius > plateRadius) continue;
                int pixel = (y * Width + x) * 4;
                Pixels[pixel] = Pixels[pixel + 1] = Pixels[pixel + 2] = 255;
                if (x < logoLeft || y < logoTop || x >= logoLeft + logoSize || y >= logoTop + logoSize) continue;
                int sx = (x - logoLeft) * logoWidth / logoSize, sy = (y - logoTop) * logoHeight / logoSize;
                int source = (sy * logoWidth + sx) * 4;
                for (int channel = 0; channel < 3; channel++)
                    Pixels[pixel + channel] = (byte)(255 - (255 - logo[source + channel]) * logo[source + 3] / 255);
            }
    }

    public static BrandedQr Create(string text, byte[] logo, int logoWidth, int logoHeight)
    {
        if (logoWidth is < 1 or > 1024 || logoHeight is < 1 or > 1024 || logo.Length != checked(logoWidth * logoHeight * 4)) throw new ArgumentException("Invalid QR logo");
        if (Encoding.UTF8.GetByteCount(text) is < 1 or > 2300) throw new ProfileEditException("Данные слишком велики для QR-кода. Передайте их ссылкой или файлом.");
        BitMatrix encode(ErrorCorrectionLevel correction) => new QRCodeWriter().encode(text, BarcodeFormat.QR_CODE, 0, 0,
            new Dictionary<EncodeHintType, object> { [EncodeHintType.CHARACTER_SET] = "UTF-8", [EncodeHintType.ERROR_CORRECTION] = correction, [EncodeHintType.MARGIN] = 4 });
        try
        {
            var centered = new BrandedQr(encode(ErrorCorrectionLevel.H), logo, logoWidth, logoHeight, true);
            if (Read(centered.Pixels, centered.Width, centered.Height) == text) return centered;
            Array.Clear(centered.Pixels);
        }
        catch (WriterException) { } // Dense codes may fit only at lower correction.
        try
        {
            var footer = new BrandedQr(encode(ErrorCorrectionLevel.L), logo, logoWidth, logoHeight, false);
            if (Read(footer.Pixels, footer.Width, footer.Height) == text) return footer;
            Array.Clear(footer.Pixels);
        }
        catch (WriterException) { }
        throw new ProfileEditException("Не удалось создать читаемый QR-код. Передайте данные ссылкой или файлом.");
    }

    public static string? Read(byte[] bgra, int width, int height)
    {
        if (width is < 1 or > 4096 || height is < 1 or > 4096 || bgra.Length != checked(width * height * 4)) throw new InvalidDataException();
        var reader = new BarcodeReaderGeneric { Options = new DecodingOptions { PossibleFormats = [BarcodeFormat.QR_CODE], TryHarder = true }, AutoRotate = true };
        return reader.Decode(new RGBLuminanceSource(bgra, width, height, RGBLuminanceSource.BitmapFormat.BGRA32))?.Text;
    }

    public string CreateSvg()
    {
        static string number(double value) => value.ToString(CultureInfo.InvariantCulture);
        var svg = new StringBuilder($"<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" width=\"{Width}\" height=\"{Height}\" viewBox=\"0 0 {Width} {Height}\"><rect width=\"{Width}\" height=\"{Height}\" fill=\"white\"/><path fill=\"black\" transform=\"scale({scale})\" d=\"");
        for (int y = 0; y < matrix.Height; y++) for (int x = 0; x < matrix.Width; x++)
            if (matrix[x, y]) svg.Append($"M{x} {y}h1v1h-1z");
        string cx = number(logoLeft + logoSize / 2.0), cy = number(logoTop + logoSize / 2.0);
        svg.Append($"\"/><circle cx=\"{cx}\" cy=\"{cy}\" r=\"{number(logoSize * .74)}\" fill=\"white\"/>");
        return svg.Append($"<image x=\"{logoLeft}\" y=\"{logoTop}\" width=\"{logoSize}\" height=\"{logoSize}\" xlink:href=\"data:image/png;base64,{Convert.ToBase64String(TransferQr.LauncherIconBytes())}\"/></svg>").ToString();
    }
}
