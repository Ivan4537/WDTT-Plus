using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.Web.WebView2.Core;
using Tarvis.Core;
using Tarvis.Platform;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private readonly Dictionary<string, (VkBrowserNetwork Network, CoreWebView2Environment Environment)> vkBrowserEnvironments = [];
    private async Task<CoreWebView2Environment> VkEnvironmentAsync(string scope)
    {
        if (vkBrowserEnvironments.TryGetValue(scope, out var saved)) return saved.Environment;
        try
        {
            if (string.IsNullOrWhiteSpace(CoreWebView2Environment.GetAvailableBrowserVersionString())) throw new VkAccountException("WEB_RUNTIME");
        }
        catch (FileNotFoundException) { throw new VkAccountException("WEB_RUNTIME"); }
        catch (System.Runtime.InteropServices.COMException e) when (e.HResult == unchecked((int)0x80070002)) { throw new VkAccountException("WEB_RUNTIME"); }
        var storage = new BrowserProfileStorage(Path.Combine(VkAccounts.Root, "vk-calls"), scope); storage.Prepare();
        string folder = Path.Combine(storage.Folder, "calls"); BrowserProfileStorage.CheckPath(folder);
        var network = new VkBrowserNetwork();
        try
        {
            var environment = await CoreWebView2Environment.CreateWithOptionsAsync(null, folder,
                new CoreWebView2EnvironmentOptions { AdditionalBrowserArguments = "--proxy-server=" + network.Proxy + " --disable-quic" });
            vkBrowserEnvironments.Add(scope, (network, environment)); return environment;
        }
        catch { await network.DisposeAsync(); throw; }
    }
    private static void ConfigureVkBrowser(CoreWebView2 core)
    {
        core.Settings.AreDevToolsEnabled = false; core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.AreHostObjectsAllowed = false; core.Settings.IsPasswordAutosaveEnabled = false;
        core.Settings.IsGeneralAutofillEnabled = false;
        core.PermissionRequested += (_, args) => args.State = CoreWebView2PermissionState.Deny;
        core.DownloadStarting += (_, args) => args.Cancel = true;
        core.ServerCertificateErrorDetected += (_, args) => args.Action = CoreWebView2ServerCertificateErrorAction.Cancel;
    }
    private async Task ClearVkBrowserAsync(string scope)
    {
        var environment = await VkEnvironmentAsync(scope);
        var browser = new WebView2 { Width = 1, Height = 1, Opacity = 0 };
        body.Children.Add(browser);
        try { await browser.EnsureCoreWebView2Async(environment); await browser.CoreWebView2.Profile.ClearBrowsingDataAsync(); }
        finally { body.Children.Remove(browser); browser.Close(); }
    }
    private async Task ShowVkLoginAsync(VkAccountRuntime actor, int slot, string scope, bool refresh = false, bool challenge = false)
    {
        if (!challenge && VkAccountPolicy.LoginRetryIssue(actor.View.Status, actor.View.PauseUntil, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) is { } pause)
            throw new VkAccountException(pause, localGate: true);
        bool freshToken = refresh || actor.View.Uid > 0 && actor.View.AccessIssue.Length > 0 ||
            VkAccountPolicy.AccountBlocks.Contains(actor.View.Status) || VkAccountPolicy.AccountRecoveryRequired(actor.View.Status);
        string nonce = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        var environment = await VkEnvironmentAsync(scope);
        var panel = new Grid { RowSpacing = 8, Width = Math.Max(280, Math.Min(820, ((FrameworkElement)Content).XamlRoot.Size.Width - 100)),
            Height = Math.Max(280, Math.Min(640, ((FrameworkElement)Content).XamlRoot.Size.Height - 210)) };
        panel.RowDefinitions.Add(new() { Height = GridLength.Auto }); panel.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        var hint = Paragraph("Официальная страница ВК · прямая сеть компьютера"); panel.Children.Add(hint);
        var area = new Grid(); Grid.SetRow(area, 1); panel.Children.Add(area);
        var progress = new ProgressRing { Width = 32, Height = 32, IsActive = true, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        Canvas.SetZIndex(progress, 10); area.Children.Add(progress);
        var finishing = (Border)XamlReader.Load("<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Background='{ThemeResource ApplicationPageBackgroundThemeBrush}' CornerRadius='8' Padding='24'/>");
        var finishingContent = new StackPanel { Spacing = 16, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        finishingContent.Children.Add(new ProgressRing { Width = 36, Height = 36, IsActive = true });
        finishingContent.Children.Add(InformationHeading("Завершаем вход…"));
        finishing.Child = finishingContent; finishing.Visibility = Visibility.Collapsed;
        Canvas.SetZIndex(finishing, 20); area.Children.Add(finishing);
        var dialog = Dialog(challenge ? "Проверка ВК" : "Вход в ВК", panel, scrollContent: false, preferredWidth: panel.Width + 40);
        var browsers = new List<WebView2>(); var failure = ""; bool active = true, returning = false, submitted = false, accepted = false, accepting = false;
        using var completion = new CancellationTokenSource(); bool completionStarted = false;
        JsonElement candidate = default; bool otherAccount = false;
        bool current() => active && VkOwner(slot, scope) && profiles.SelectedSlot == slot;
        void fail(string code) { if (!current() || accepted) return; failure = code; dialog.Hide(); }
        async Task waitForCompletionAsync()
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(45), completion.Token);
                if (current() && !accepted && !accepting) fail("WEB_SESSION_TIMEOUT");
            }
            catch (OperationCanceledException) { }
        }
        void watchCompletion()
        {
            if (challenge || completionStarted) return;
            completionStarted = true; _ = waitForCompletionAsync();
        }
        async Task<WebView2> pageAsync(string url)
        {
            var page = new WebView2(); browsers.Add(page); area.Children.Add(page);
            await page.EnsureCoreWebView2Async(environment);
            if (!current()) return page;
            var core = page.CoreWebView2; ConfigureVkBrowser(core);
            bool blankAllowed = true;
            core.ProcessFailed += (_, _) => { if (current() && !accepted && !accepting) fail("WEB_RENDER"); };
            core.NavigationStarting += (_, args) =>
            {
                if (current() && blankAllowed && args.Uri == "about:blank") { blankAllowed = false; return; }
                blankAllowed = false;
                if (!current() || !VkAccountPolicy.TrustedPage(args.Uri)) { args.Cancel = true; return; }
                var u = new Uri(args.Uri); hint.Text = "Официальная страница ВК · " + u.Host;
                if (!challenge && VkAccountBrowser.ReturnPage(args.Uri))
                { watchCompletion(); finishing.Visibility = Visibility.Visible; }
                else if (!submitted && !accepting) finishing.Visibility = Visibility.Collapsed;
                progress.IsActive = true; progress.Visibility = Visibility.Visible;
                if (refresh && u.Host is "id.vk.ru" or "id.vk.com") { args.Cancel = true; fail("WEB_LOGIN_REQUIRED"); }
            };
            async Task captureAsync()
            {
                if (!current() || challenge || !VkAccountPolicy.SessionPage(core.Source) || submitted) return;
                submitted = true; watchCompletion(); finishing.Visibility = Visibility.Visible; hint.Text = "Завершаем вход в ВК…";
                try { await core.ExecuteScriptAsync(VkAccountBrowser.SessionScript(nonce, freshToken)); }
                catch { if (current()) fail("WEB_RENDER"); }
            }
            // Read the committed DOM without waiting for unrelated page resources.
            core.DOMContentLoaded += async (_, _) => await captureAsync();
            core.NavigationCompleted += async (_, args) =>
            {
                if (!current()) return;
                if (accepted || accepting) return; // A late document failure cannot override a verified identity request.
                progress.IsActive = false; progress.Visibility = Visibility.Collapsed;
                if (!args.IsSuccess && args.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
                { fail(args.WebErrorStatus == CoreWebView2WebErrorStatus.HostNameNotResolved ? "NETWORK_DNS" : args.WebErrorStatus.ToString().Contains("Certificate", StringComparison.Ordinal) ? "TLS" : "NETWORK"); return; }
                if (!challenge && VkAccountBrowser.ReturnPage(core.Source) && !VkAccountPolicy.SessionPage(core.Source) && !returning)
                { returning = true; core.Navigate(VkAccountPolicy.Home); return; }
                await captureAsync();
            };
            async Task message(string source, string payload)
            {
                if (!current() || accepted || accepting || payload.Length > 24000) return;
                try
                {
                    using var json = JsonDocument.Parse(payload); var value = json.RootElement;
                    if (!value.TryGetProperty("nonce", out var n) || n.GetString() != nonce) return;
                    if (challenge)
                    {
                        if (actor.Challenge is not { } expected || !BrowserSession.SamePage(source, expected.Url) || !value.TryGetProperty("proof", out var proof)) return;
                        accepting = true; await actor.AcceptChallengeAsync(proof.GetString() ?? ""); accepted = true; dialog.Hide(); return;
                    }
                    if (value.TryGetProperty("stage", out var stage))
                    {
                        if (!VkAccountBrowser.ReturnPage(source)) return;
                        if (stage.GetString() is "capture_started" or "site_ready" or "return_ready")
                        { watchCompletion(); finishing.Visibility = Visibility.Visible; hint.Text = "Завершаем вход в ВК…"; }
                        if (stage.GetString() == "return_ready" && !VkAccountPolicy.SessionPage(source) && !returning)
                        { returning = true; core.Navigate(VkAccountPolicy.Home); }
                        return;
                    }
                    if (!VkAccountPolicy.SessionPage(source)) return;
                    if (value.TryGetProperty("error", out var error)) { fail(error.GetString() ?? "WEB_PROTOCOL"); return; }
                    candidate = value.Clone();
                    long uid = long.Parse(value.GetProperty("uid").GetString() ?? "0", System.Globalization.CultureInfo.InvariantCulture);
                    if (actor.View.Uid > 0 && actor.View.Uid != uid) { otherAccount = true; dialog.Hide(); return; }
                    accepting = true; finishing.Visibility = Visibility.Visible; await actor.AcceptLoginAsync(value.GetProperty("token").GetString() ?? "", uid, checked(value.GetProperty("expires").GetInt64() * 1000), false);
                    if (!current()) return; accepted = true; dialog.Hide();
                }
                catch (VkAccountException e) { fail(e.Code); }
                catch (OperationCanceledException) { }
                catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or OverflowException or KeyNotFoundException) { fail("WEB_PROTOCOL"); }
            }
            core.WebMessageReceived += async (_, args) => await message(args.Source, args.WebMessageAsJson);
            if (challenge) core.FrameCreated += (_, args) => args.Frame.WebMessageReceived += async (_, reply) => await message(reply.Source, reply.WebMessageAsJson);
            core.NewWindowRequested += async (_, args) =>
            {
                args.Handled = true;
                if (!current() || !(VkAccountPolicy.TrustedPage(args.Uri) || args.Uri == "about:blank" && VkAccountPolicy.TrustedPage(core.Source)) || browsers.Count >= 3) return;
                var deferral = args.GetDeferral();
                try { var popup = await pageAsync(""); if (current()) args.NewWindow = popup.CoreWebView2; }
                catch { fail("WEB_RENDER"); }
                finally { deferral.Complete(); }
            };
            // Capture starts with the official document, not its images/analytics.
            if (!challenge) await core.AddScriptToExecuteOnDocumentCreatedAsync(VkAccountBrowser.SessionScript(nonce, freshToken));
            if (challenge && actor.Challenge is { } verification) await core.AddScriptToExecuteOnDocumentCreatedAsync(BrowserSession.ChallengeScript(verification.Url, nonce));
            if (profiles.Profiles[slot].Options.CaptchaMode == "auto") await core.AddScriptToExecuteOnDocumentCreatedAsync(BrowserInteraction.CheckboxScript);
            if (url.Length > 0) core.Navigate(url);
            return page;
        }
        dialog.Opened += async (_, _) =>
        {
            try
            {
                if (actor.View.Status == "LOGOUT_PENDING") { fail("LOGOUT_PENDING"); return; }
                await pageAsync(challenge ? actor.Challenge?.Url ?? throw new VkAccountException("CAPTCHA_REQUIRED") : refresh ? VkAccountPolicy.Home : VkAccountPolicy.Login);
            }
            catch (VkAccountException e) { fail(e.Code); }
            catch { fail("WEB_RENDER"); }
        };
        try { await dialog.ShowAsync(); }
        finally { active = false; completion.Cancel(); foreach (var page in browsers) { area.Children.Remove(page); page.Close(); } }
        if (!VkOwner(slot, scope)) return;
        if (otherAccount && await ConfirmAsync("Использовать другой аккаунт ВК?", "В этом профиле будет заменён сохранённый аккаунт ВК. Другие профили не изменятся.", "Заменить"))
        {
            await StopVkProfileAsync(slot);
            await actor.AcceptLoginAsync(candidate.GetProperty("token").GetString() ?? "", long.Parse(candidate.GetProperty("uid").GetString()!),
                checked(candidate.GetProperty("expires").GetInt64() * 1000), true);
            accepted = true;
        }
        if (failure.Length > 0) throw new VkAccountException(failure);
        if (accepted) ShowSuccess(challenge ? "Проверка пройдена. Повторите нужное действие." : "Аккаунт ВК сохранён в этом профиле.");
    }
}
