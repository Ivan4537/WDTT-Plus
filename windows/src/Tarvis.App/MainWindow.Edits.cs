using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private string? savedEditorState;

    private string EditorState()
    {
        // Compare the complete form, including temporarily invalid input. Do
        // not validate/save on each keystroke or keep plaintext snapshots.
        static string Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Name = name.Text, Host = host.Text, Password = password.Password, Hashes = hashes.Password,
            Ports = new[] { Number(dtls.Value), Number(wg.Value), Number(local.Value), Number(proxy.Value) },
            Workers = Number(workers.Value), Mode = mode.SelectedIndex, Stream = stream.IsChecked, Sni = sni.Text,
            Experiment = experiment.SelectedIndex, Fingerprint = fingerprint.SelectedIndex, Captcha = captchaMode.SelectedIndex,
            HashFallback = hashFallback.IsChecked, ConfigFirst = configFirst.IsChecked, VkCalls = vkCalls.IsChecked,
            ProxyUdp = proxyUdp.IsChecked, ProxyAuth = proxyAuth.IsChecked, ProxyUser = proxyUser.Text, ProxyPassword = proxyPassword.Password,
            Routing = routingMode.SelectedIndex, Rules = routingRules.Text,
            ApplicationMode = applicationMode.SelectedIndex, Applications = routedApplications.ToArray(),
            Dns = SelectedDns.Addresses, CustomDns = SelectedDns.Custom ? routingCustomDns.Text : "",
            Trusted = trustedWifiEnabled.IsOn, Ssids = trustedSsids
        });
        try { return Convert.ToHexString(SHA256.HashData(data)); }
        finally { CryptographicOperations.ZeroMemory(data); }
    }

    private void ProfileFieldsChanged()
    {
        if (loading) return;
        dirty = savedEditorState != null && savedEditorState != EditorState();
        RefreshUiState();
    }
}
