using System.Globalization;
using System.Xml.Linq;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.Core.Tests;

public sealed class TransferQrTests
{
    [Theory] [InlineData("Дом")] [InlineData("Длинный профиль с четырьмя хешами")]
    public void ExportContainsCanonicalBrandAndCanBeDecoded(string name)
    {
        var value = new ConnectionSettings { Host = "example.com", Password = "synthetic-password", Hashes = "synthetic-hash-one,synthetic-hash-two,synthetic-hash-three,synthetic-hash-four", Name = name };
        string link = ConnectionLink.Build(value), svg = TransferQr.CreateSvg(link);
        var doc = XDocument.Parse(svg); XNamespace ns = "http://www.w3.org/2000/svg";
        int width = int.Parse(doc.Root!.Attribute("viewBox")!.Value.Split(' ')[2]);
        int height = width + 14, scale = 6;
        byte[] bgra = Enumerable.Repeat((byte)255, width * height * scale * scale * 4).ToArray();
        string commands = doc.Root.Element(ns + "path")!.Attribute("d")!.Value;
        foreach (string part in commands.Split('M', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] xy = part.Split('h')[0].Split(' '); int x = int.Parse(xy[0]), y = int.Parse(xy[1]);
            for (int dy = 0; dy < scale; dy++) for (int dx = 0; dx < scale; dx++)
            {
                int index = ((y * scale + dy) * width * scale + x * scale + dx) * 4;
                bgra[index] = bgra[index + 1] = bgra[index + 2] = 0;
            }
        }
        Assert.Equal(link, TransferQr.Decode(bgra, width * scale, height * scale));
        string image = doc.Root.Element(ns + "image")!.Attribute(XName.Get("href", "http://www.w3.org/1999/xlink"))!.Value;
        using var canonical = typeof(TransferQr).Assembly.GetManifestResourceStream("Tarvis.Launcher.png")!;
        using var copy = new MemoryStream(); canonical.CopyTo(copy);
        Assert.Equal(copy.ToArray(), Convert.FromBase64String(image["data:image/png;base64,".Length..]));
    }
    [Fact] public void RejectsOversizedImageBeforeDecoding() => Assert.Throws<InvalidDataException>(() => TransferQr.Decode([], 4097, 4097));
    [Theory] [InlineData(16)] [InlineData(400)]
    public void RasterExportDecodesToTheCompleteConnection(int hashLength)
    {
        string link = ConnectionLink.Build(new ConnectionSettings { Host = "example.invalid", Password = "synthetic-password", Name = "Тестовый профиль",
            Hashes = string.Join(',', Enumerable.Range(0, 4).Select(i => new string((char)('A' + i), hashLength))) });
        var raster = TransferQr.CreateBgra32(link);
        try { Assert.Equal(link, TransferQr.Decode(raster.Pixels, raster.Width, raster.Height)); }
        finally { Array.Clear(raster.Pixels); }
    }
    [Fact] public void SvgUsesInvariantCoordinates()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ru-RU");
            var svg = TransferQr.CreateSvg(ConnectionLink.Build(new ConnectionSettings { Host = "example.com", Password = "synthetic", Hashes = "synthetic-hash" }));
            Assert.DoesNotContain(",5", svg);
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }
    [Fact] public void NewClientWithoutHashesCanBeSharedAndReadAsQr()
    {
        string link = ConnectionLink.Build(new() { Host = "example.invalid", Password = "synthetic-password", Name = "Новый клиент" });
        Assert.Contains("<svg", TransferQr.CreateSvg(link));
        Assert.Contains("<svg", TransferQr.CreateCodeSvg(link));
        var raster = TransferQr.CreateBgra32(link);
        try
        {
            string decoded = TransferQr.Decode(raster.Pixels, raster.Width, raster.Height);
            Assert.Equal(link, decoded);
            Assert.Empty(ConnectionLink.Parse(decoded, allowMissingHashes: true).Hashes);
            Assert.Throws<FormatException>(() => ConnectionLink.Parse(decoded));
        }
        finally { Array.Clear(raster.Pixels); }
    }
}
