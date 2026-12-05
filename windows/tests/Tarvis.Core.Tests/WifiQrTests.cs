using Tarvis.Core;
using ZXing.Client.Result;

namespace Tarvis.Core.Tests;

public sealed class WifiQrTests
{
    [Theory]
    [InlineData("Synthetic Wi-Fi", "synthetic-password")]
    [InlineData("Сеть;A,B:C\\D\"E", "a;,:\\\" bcdef")]
    [InlineData("ABCD", "0123456789abcdef")]
    public void Branded_qr_and_wifi_parser_preserve_exact_credentials(string name, string password)
    {
        string content = WifiQr.Content(name, password);
        byte[] logo = Enumerable.Range(0, 64 * 64).SelectMany(_ => new byte[] { 80, 35, 120, 255 }).ToArray();
        var qr = BrandedQr.Create(content, logo, 64, 64);
        string decoded = Assert.IsType<string>(BrandedQr.Read(qr.Pixels, qr.Width, qr.Height));
        var result = new ZXing.Result(decoded, [], [], ZXing.BarcodeFormat.QR_CODE);
        var wifi = Assert.IsType<WifiParsedResult>(ResultParser.parseResult(result));
        Assert.Equal(name, wifi.Ssid); Assert.Equal(password, wifi.Password);
        Assert.Equal("WPA", wifi.NetworkEncryption); Assert.True(qr.CenteredLogo);
    }
    [Theory]
    [InlineData("", "synthetic-password")]
    [InlineData("Synthetic", "")]
    [InlineData("Synthetic\nS:other", "synthetic-password")]
    public void Missing_or_invalid_windows_credentials_are_not_encoded(string name, string password) =>
        Assert.Throws<ProfileEditException>(() => WifiQr.Content(name, password));
}
