using System.Globalization;
using System.Xml.Linq;
using Tarvis.Core;

namespace Tarvis.Core.Tests;

public sealed class BrandedQrTests
{
    private static byte[] Logo() => Enumerable.Range(0, 64 * 64).SelectMany(index => new byte[] { 80, 35, (byte)(index % 200), 255 }).ToArray();

    [Theory]
    [InlineData("socks5://tarvis:synthetic@192.168.42.1:1080#%D0%A2%D0%90%D0%A0%D0%92%D0%98%D0%A1%20%C2%B7%20%D0%A7%D0%B5%D1%85%D0%B8%D1%8F")]
    [InlineData("tg://socks?server=192.168.42.1&port=1080&user=tarvis&pass=synthetic")]
    public void Centered_logo_keeps_the_complete_link_readable(string content)
    {
        var image = BrandedQr.Create(content, Logo(), 64, 64);
        Assert.Equal(content, BrandedQr.Read(image.Pixels, image.Width, image.Height));
        Assert.True(image.CenteredLogo); Assert.Equal(image.Width, image.Height);
        int center = (image.Height / 2 * image.Width + image.Width / 2) * 4;
        Assert.NotEqual((byte)255, image.Pixels[center]);
    }

    [Fact]
    public void Dense_payload_preserves_modules_and_moves_logo_below_code()
    {
        var random = new Random(149);
        string content = string.Concat(Enumerable.Range(0, 2200).Select(_ => (char)random.Next(33, 127)));
        var image = BrandedQr.Create(content, Logo(), 64, 64);
        Assert.False(image.CenteredLogo); Assert.True(image.Height > image.Width);
        Assert.Equal(content, BrandedQr.Read(image.Pixels, image.Width, image.Height));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Complete_logo_is_preserved_without_a_circular_crop(bool dense)
    {
        var random = new Random(149);
        string content = dense ? string.Concat(Enumerable.Range(0, 2200).Select(_ => (char)random.Next(33, 127))) : "synthetic QR link";
        var image = BrandedQr.Create(content, Logo(), 64, 64);
        var svg = XDocument.Parse(image.CreateSvg()); XNamespace ns = "http://www.w3.org/2000/svg";
        var logo = svg.Root!.Element(ns + "image")!;
        int left = int.Parse(logo.Attribute("x")!.Value), top = int.Parse(logo.Attribute("y")!.Value);
        int size = int.Parse(logo.Attribute("width")!.Value);
        foreach (var (x, y) in new[] { (left, top), (left + size - 1, top), (left, top + size - 1), (left + size - 1, top + size - 1) })
            Assert.Equal((byte)80, image.Pixels[(y * image.Width + x) * 4]);
        Assert.Null(logo.Attribute("clip-path"));
        Assert.Equal(content, BrandedQr.Read(image.Pixels, image.Width, image.Height));
    }

    [Fact]
    public void Svg_keeps_canonical_icon_and_invariant_coordinates()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ru-RU");
            var image = BrandedQr.Create("synthetic QR link", Logo(), 64, 64);
            var svg = XDocument.Parse(image.CreateSvg()); XNamespace ns = "http://www.w3.org/2000/svg";
            string href = svg.Root!.Element(ns + "image")!.Attribute(XName.Get("href", "http://www.w3.org/1999/xlink"))!.Value;
            Assert.Equal(TransferQr.LauncherIconBytes(), Convert.FromBase64String(href["data:image/png;base64,".Length..]));
            Assert.DoesNotContain(',', svg.Root.Element(ns + "circle")!.Attribute("r")!.Value);
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Fact] public void Oversized_or_invalid_images_are_rejected()
    {
        Assert.Throws<ArgumentException>(() => BrandedQr.Create("test", [], 64, 64));
        Assert.Throws<ProfileEditException>(() => BrandedQr.Create(new string('x', 2301), Logo(), 64, 64));
        Assert.Throws<InvalidDataException>(() => BrandedQr.Read([], 4097, 4097));
    }
}
