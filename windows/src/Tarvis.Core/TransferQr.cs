using System.Text;
using Tarvis.Protocol;
using ZXing;
using ZXing.Common;
using ZXing.QrCode;
using ZXing.QrCode.Internal;

namespace Tarvis.Core;

public static class TransferQr
{
    // Белый футер сохраняет все модули и тихую зону даже у плотных профилей.
    // Для QR используется уменьшенная PNG-копия логотипа Windows с прозрачностью.
    public static string CreateSvg(string connectionLink) => CreateSvg(connectionLink, true);

    // SvgImageSource WinUI не отображает PNG внутри SVG. Для окна выводим
    // код и исходную PNG отдельными элементами, сохраняя общий белый футер.
    public static string CreateCodeSvg(string connectionLink) => CreateSvg(connectionLink, false);

    public static byte[] LauncherIconBytes()
    {
        using var icon = typeof(TransferQr).Assembly.GetManifestResourceStream("Tarvis.Launcher.png")!;
        using var bytes = new MemoryStream(); icon.CopyTo(bytes);
        return bytes.ToArray();
    }

    private static BitMatrix Encode(string connectionLink)
    {
        _ = ConnectionLink.Parse(connectionLink, allowMissingHashes: true);
        if (Encoding.UTF8.GetByteCount(connectionLink) > 2300) throw new ProfileEditException("Профиль слишком большой для QR. Экспортируйте его в .wdtt.");
        var hints = new Dictionary<EncodeHintType, object> { [EncodeHintType.CHARACTER_SET] = "UTF-8", [EncodeHintType.ERROR_CORRECTION] = ErrorCorrectionLevel.M, [EncodeHintType.MARGIN] = 4 };
        BitMatrix matrix;
        try { matrix = new QRCodeWriter().encode(connectionLink, BarcodeFormat.QR_CODE, 0, 0, hints); }
        catch { throw new ProfileEditException("Профиль не помещается в QR. Экспортируйте его в .wdtt."); }
        return matrix;
    }

    public static (byte[] Pixels, int Width, int Height) CreateBgra32(string connectionLink)
    {
        var matrix = Encode(connectionLink);
        const int scale = 8;
        int width = matrix.Width * scale, height = (matrix.Height + 14) * scale;
        byte[] pixels = new byte[checked(width * height * 4)];
        Array.Fill(pixels, (byte)255);
        for (int y = 0; y < matrix.Height; y++) for (int x = 0; x < matrix.Width; x++)
            if (matrix[x, y])
                for (int dy = 0; dy < scale; dy++) for (int dx = 0; dx < scale; dx++)
                {
                    int offset = ((y * scale + dy) * width + x * scale + dx) * 4;
                    pixels[offset] = pixels[offset + 1] = pixels[offset + 2] = 0;
                }
        return (pixels, width, height);
    }

    private static string CreateSvg(string connectionLink, bool branding)
    {
        var matrix = Encode(connectionLink);
        int width = matrix.Width, footer = branding ? 14 : 0;
        var svg = new StringBuilder($"<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" width=\"{width * 8}\" height=\"{(width + footer) * 8}\" viewBox=\"0 0 {width} {width + footer}\"><rect width=\"{width}\" height=\"{width + footer}\" fill=\"white\"/><path fill=\"black\" d=\"");
        for (int y = 0; y < matrix.Height; y++) for (int x = 0; x < width; x++)
            if (matrix[x, y]) svg.Append($"M{x} {y}h1v1h-1z");
        svg.Append("\"/>");
        if (!branding) return svg.ToString() + "</svg>";
        // Все координаты записываются с invariant culture, включая системы с запятой.
        return svg.ToString() +
            $"<image x=\"{((width - 10) / 2.0).ToString(System.Globalization.CultureInfo.InvariantCulture)}\" y=\"{width + 2}\" width=\"10\" height=\"10\" xlink:href=\"data:image/png;base64,{Convert.ToBase64String(LauncherIconBytes())}\"/></svg>";
    }
    public static string Decode(byte[] bgra, int width, int height)
    {
        if (width is < 1 or > 4096 || height is < 1 or > 4096 || bgra.Length != checked(width * height * 4)) throw new InvalidDataException();
        var reader = new BarcodeReaderGeneric { Options = new DecodingOptions { PossibleFormats = [BarcodeFormat.QR_CODE], TryHarder = true }, AutoRotate = true };
        var result = reader.Decode(new RGBLuminanceSource(bgra, width, height, RGBLuminanceSource.BitmapFormat.BGRA32));
        if (result?.Text is not { } text || text.Length > ConnectionLink.MaxInputChars) throw new ProfileEditException("На изображении не найден читаемый QR подключения TARVIS.");
        _ = ConnectionLink.Parse(text, allowMissingHashes: true);
        return text;
    }
}
