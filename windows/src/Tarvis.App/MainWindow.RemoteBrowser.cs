using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.Web.WebView2.Core;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private async Task<BrowserOutcome> ShowRemoteBrowserAsync(RemoteLaunch launch, int slot, string binding, bool compatible = false)
    {
        var view = compatible ? launch.Browser?.Compatible : launch.Browser;
        if (view == null) throw new ProfileEditException("Сервис не предоставил выбранное встроенное окно. Проверьте доступ или выберите другой способ входа.", "managed_access");
        string target = view?.Url ?? launch.EmbeddedUrl;
        if (!BrowserInteraction.TrustedPage(target)) throw new ProfileEditException("Адрес окна не прошёл проверку.");
        if (profiles.Profiles[slot].BrowserId.Length == 0)
        {
            var candidate = ProfileEdits.Clone(profiles); candidate.Profiles[slot].BrowserId = Guid.NewGuid().ToString("D");
            Commit(candidate);
        }
        string owner = profiles.Profiles[slot].BrowserId;
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tarvis");
        var storage = new BrowserProfileStorage(root, BrowserProfileStorage.Scope(profiles, slot)); storage.Prepare();
        var state = new BrowserSession(); using var lifetime = new CancellationTokenSource();
        using var phase = new CancellationTokenSource();
        using var network = new BrowserResourceClient(Path.Combine(root, "browser-requests"));
        string nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        string? document = null; bool busyLogout = false, accountAccepted = false; int generation = 0;
        string desktopAgent = "", verificationDetail = "";
        bool explicitChallenge = false, revealCaptcha = false;
        DateTimeOffset? captchaSince = null;
        var captchaFrames = new Dictionary<string, (string Source, BrowserCaptcha View)>();
        var runtimeReplies = new List<Action<string>>();
        bool pageVisible = compatible; int preferredWidth = 760;
        DateTimeOffset lastProgress = DateTimeOffset.UtcNow; bool preflightExpired = false;
        BrowserOutcome outcome = BrowserOutcome.Closed;
        CoreWebView2Environment? environment = null;
        WebView2? browser = null, popup = null;
        TaskCompletionSource<string>? accountReply = null, popupReply = null;
        var explanation = Paragraph("Вход ВК хранится отдельно для «" + profiles.Profiles[slot].DisplayName + "». Перед получением подтвердите аккаунт.");
        explanation.IsTextSelectionEnabled = true;
        var progress = new ProgressBar { IsIndeterminate = true, Height = 3 };
        var area = new Grid(); var accountName = Paragraph(""); accountName.FontSize = 18;
        var hashProgress = new BrowserProgressView();
        var working = hashProgress.Card; working.Visibility = Visibility.Collapsed;
        var accountPanel = new StackPanel { Spacing = 12, Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
        var accept = new Button { Content = "Продолжить с этим аккаунтом" };
        accountPanel.Children.Add(Paragraph("Аккаунт ВК этого VPN-профиля")); accountPanel.Children.Add(accountName); accountPanel.Children.Add(accept);
        var overlayContent = new Grid(); overlayContent.Children.Add(working); overlayContent.Children.Add(accountPanel);
        var overlay = (Border)XamlReader.Load("<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Background='{ThemeResource ApplicationPageBackgroundThemeBrush}' CornerRadius='8' Padding='16'/>");
        overlay.Name = "HashProgressSurface";
        overlay.SizeChanged += (_, _) => hashProgress.Fit(overlay.ActualHeight - 32);
        overlay.Child = new ScrollViewer { Content = overlayContent, Padding = new Thickness(0, 0, 20, 4), HorizontalContentAlignment = HorizontalAlignment.Stretch, HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        area.Children.Add(overlay);
        var logout = new Button { Content = "Выйти из ВК", IsEnabled = false };
        var back = new Button { Content = "Отменить вход", Visibility = Visibility.Collapsed };
        var fallback = new Button { Content = compatible ? "Открыть во внешнем браузере" : "Резервный вход в приложении", Visibility = Visibility.Collapsed };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 }; actions.Children.Add(logout); actions.Children.Add(back);
        var panel = new Grid { RowSpacing = 8 };
        // Keep local session controls above the web viewport, even when the
        // page or ContentDialog needs more room than is currently available.
        foreach (var child in new FrameworkElement[] { explanation, actions, progress, area, fallback })
        {
            panel.RowDefinitions.Add(new() { Height = ReferenceEquals(child, area) ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
            Grid.SetRow(child, panel.Children.Count); panel.Children.Add(child);
        }
        var dialog = Dialog("ВК-хеши · " + profiles.Profiles[slot].DisplayName, panel, scrollContent: false);
        dialog.Resources["ContentDialogMaxWidth"] = 1120d;
        dialog.Resources["ContentDialogMinWidth"] = 0d;
        dialog.Resources["ContentDialogPadding"] = new Thickness(16);
        var xamlRoot = ((FrameworkElement)Content).XamlRoot;
        double dialogChrome = 184;
        FrameworkElement? titlePart = null, commandPart = null;
        Help(logout, "Удалить сохранённый вход ВК только из выбранного VPN-профиля. Другие профили не изменятся.");
        Help(back, "Закрыть дополнительное окно входа или CAPTCHA без автоматического повтора запроса.");
        Help(fallback, "Выбрать резервный способ входа. Доступно только до начала получения ВК-хешей.");
        bool current() => !closing && !state.Closed && profiles.SelectedSlot == slot && profiles.Profiles[slot].Binding == binding && profiles.Profiles[slot].BrowserId == owner;
        bool savedOwner()
        {
            try
            {
                var saved = vault.Load();
                return saved.DeviceId == profiles.DeviceId && saved.SelectedSlot == slot &&
                    saved.Profiles[slot].Binding == binding && saved.Profiles[slot].BrowserId == owner;
            }
            catch { return false; }
        }
        void size()
        {
            if (xamlRoot.Size.Width <= 0 || xamlRoot.Size.Height <= 0) return;
            var viewport = BrowserViewport.Fit(xamlRoot.Size.Width, xamlRoot.Size.Height, preferredWidth, dialogChrome);
            panel.Width = viewport.Width; panel.Height = viewport.Height;
            dialog.Resources["ContentDialogMaxHeight"] = Math.Max(1, xamlRoot.Size.Height - 24);
            actions.Orientation = viewport.Width < 560 ? Orientation.Vertical : Orientation.Horizontal;
        }
        void resized(XamlRoot sender, XamlRootChangedEventArgs args) => size();
        void measured(object? sender, object args)
        {
            if (titlePart == null || commandPart == null || titlePart.ActualHeight <= 0 || commandPart.ActualHeight <= 0) return;
            // Account for wrapped titles and Windows text scaling, including
            // native buttons. Keep the page below the measured dialog chrome.
            double chrome = Math.Max(184, titlePart.ActualHeight + titlePart.Margin.Top + titlePart.Margin.Bottom + commandPart.ActualHeight + 58);
            if (Math.Abs(chrome - dialogChrome) < .5) return;
            dialogChrome = chrome; size();
        }
        size();
        void present(bool visible)
        {
            pageVisible = visible;
            bool showPage = visible || revealCaptcha && popup == null;
            progress.Visibility = showPage ? Visibility.Visible : Visibility.Collapsed;
            // Keep the page attached and visible to its renderer. A native
            // surface covers desktop chrome and blocks unintended input.
            if (browser != null) browser.IsHitTestVisible = showPage;
            overlay.Visibility = showPage ? Visibility.Collapsed : Visibility.Visible;
            working.Visibility = showPage || accountPanel.Visibility == Visibility.Visible || popup != null ? Visibility.Collapsed : Visibility.Visible;
        }
        void captchaState()
        {
            state.Verify(explicitChallenge || captchaFrames.Count > 0);
            hashProgress.Captcha(state.Challenge);
            if (!state.Challenge) { captchaSince = null; revealCaptcha = false; lastProgress = DateTimeOffset.UtcNow; }
            else captchaSince ??= DateTimeOffset.UtcNow;
            if (state.Challenge) fallback.Visibility = Visibility.Collapsed;
            else if (state.Failed) fallback.Visibility = state.CanFallback && popup == null ? Visibility.Visible : Visibility.Collapsed;
            present(pageVisible);
            string signal = JsonSerializer.Serialize(new { kind = "captcha", context = view!.Context, nonce, pending = state.Challenge });
            foreach (var reply in runtimeReplies) { try { reply(signal); } catch { } }
        }
        void failure(string message)
        {
            state.Fail();
            revealCaptcha = false;
            accountReply?.TrySetCanceled(); accountPanel.Visibility = Visibility.Collapsed;
            explanation.Text = verificationDetail.Length > 0 ? verificationDetail + "\n" + message : message;
            hashProgress.Stop(state.Locked ? "Получение прервано. Закройте это окно и нажмите «Проверить готовность»: уже созданные хеши не будут запрашиваться заново." :
                compatible ? "Вход не завершён. Можно явно открыть внешний браузер кнопкой ниже или закрыть окно и попробовать позже." :
                "Вход не завершён. Можно выбрать резервный вход внутри приложения или закрыть окно и попробовать позже.", state.Locked);
            if (popup == null) present(false);
            progress.IsIndeterminate = false;
            fallback.Visibility = view != null && state.CanFallback && popup == null ? Visibility.Visible : Visibility.Collapsed;
        }
        void cancelPending()
        {
            accountReply?.TrySetCanceled(); accountReply = null;
            popupReply?.TrySetCanceled(); popupReply = null;
            accountPanel.Visibility = Visibility.Collapsed; back.Visibility = Visibility.Collapsed;
        }
        void finishDocument(string uri)
        {
            string result = uri.StartsWith("wdtt://", StringComparison.OrdinalIgnoreCase) ? RemoteDocuments.ActivationDocument(uri).AbsoluteUri : uri;
            result = RemoteDocuments.DocumentLink(result).AbsoluteUri;
            document = result; outcome = BrowserOutcome.Complete; dialog.Hide();
        }
        async Task message(string source, string json, Action<string> reply, int version)
        {
            if (!current() || version != generation || view == null || json.Length > 18000) return;
            string id = "";
            try
            {
                using var payload = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 4 }); var data = payload.RootElement;
                if (!state.Accepts(source, view.Source, data.GetProperty("context").GetString()!, view.Context, data.GetProperty("nonce").GetString()!, nonce)) return;
                if (!runtimeReplies.Contains(reply) && runtimeReplies.Count < 16) { runtimeReplies.Add(reply); captchaState(); }
                lastProgress = DateTimeOffset.UtcNow;
                id = data.GetProperty("id").GetString() ?? "";
                if (!System.Text.RegularExpressions.Regex.IsMatch(id, "\\A[a-f0-9]{32}\\z")) return;
                var value = data.GetProperty("value"); object? result = true;
                switch (data.GetProperty("method").GetString())
                {
                    case "lock":
                        if (busyLogout || state.Failed || !accountAccepted || !savedOwner()) throw new InvalidOperationException();
                        // The provider can resolve authorization just before its
                        // challenge DOM disappears. Wait for that visibility
                        // barrier, without dispatching or repeating an operation.
                        while (state.Challenge)
                        {
                            await Task.Delay(100, lifetime.Token);
                            if (!current() || version != generation || busyLogout || state.Failed || !savedOwner()) throw new OperationCanceledException();
                        }
                        state.Lock(); fallback.Visibility = Visibility.Collapsed;
                        explanation.Text = "Хеши будут сохранены только в выбранном VPN-профиле. Дождитесь завершения получения."; break;
                    case "account":
                        if (state.Failed || state.Locked || accountReply != null) throw new InvalidOperationException();
                        string name = value.GetProperty("name").GetString() ?? "";
                        if (name.Length is < 1 or > 160 || name.Any(char.IsControl)) throw new FormatException();
                        accountName.Text = name; progress.IsIndeterminate = false;
                        accountPanel.Visibility = Visibility.Visible;
                        present(false);
                        accountReply = new(TaskCreationOptions.RunContinuationsAsynchronously);
                        result = await accountReply.Task; accountReply = null;
                        if (!current() || version != generation) return;
                        accountAccepted = Equals(result, "continue");
                        accountPanel.Visibility = Visibility.Collapsed; accountName.Text = "";
                        hashProgress.Stage("ACCOUNT_READY");
                        explanation.Text = "Аккаунт подтверждён. Подготавливаем получение для выбранного VPN-профиля.";
                        present(compatible);
                        progress.IsIndeterminate = true; break;
                    case "progress":
                        if (!state.Failed)
                        {
                            string stage = value.TryGetProperty("stage", out var stageValue) ? stageValue.GetString() ?? "" : "";
                            progress.IsIndeterminate = stage != "DELIVER_FAILED" && !state.Challenge;
                            hashProgress.Stage(stage);
                        }
                        break;
                    case "presentation":
                        if (state.Failed) break;
                        string text = value.GetProperty("text").GetString() ?? "";
                        if (text.Length > 220 || text.Any(char.IsControl)) throw new FormatException();
                        bool loading = value.TryGetProperty("busy", out var busy) && busy.GetBoolean();
                        hashProgress.Message(text, loading);
                        progress.IsIndeterminate = loading;
                        if (accountPanel.Visibility != Visibility.Visible && popup == null)
                        {
                            preferredWidth = value.TryGetProperty("width", out var width) ? Math.Clamp(width.GetInt32(), 240, 960) : 448;
                            present(value.GetProperty("visible").GetBoolean()); size();
                        }
                        break;
                    case "failed":
                        if (state.Failed) break;
                        string reason = value.TryGetProperty("reason", out var reasonValue) ? reasonValue.GetString() ?? "" : "";
                        string detail = reason switch {
                            "network" => "ВК не ответил вовремя. Проверьте сеть.",
                            "init" => "Встроенный сеанс ВК не запустился. Можно выбрать резервный вход в приложении.",
                            "auth" => "ВК не подтвердил вход или разрешение для этого аккаунта.",
                            "session" => "Страница ВК не передала данные текущего входа.",
                            "captcha" => "Проверка CAPTCHA не завершена.",
                            "result" => "Ответ ВК не удалось безопасно применить. Новое получение автоматически не запускается.",
                            "script" => "Сервис не загрузил программу получения хешей. Это ошибка загрузки, а не отказ авторизации ВК.",
                            _ => "ВК не завершил этот способ получения хешей."
                        };
                        if (value.TryGetProperty("code", out var errorCode) && errorCode.TryGetInt32(out int code) && code is > 0 and <= 999999)
                            detail += " Код ВК: " + code + ".";
                        failure(detail); break;
                    case "document": finishDocument(value.GetProperty("url").GetString()!); break;
                    case "open":
                        if (state.Failed) throw new InvalidOperationException();
                        result = await openPopup(value.GetProperty("url").GetString()!, false, version); break;
                    case "challenge":
                        if (state.Failed) throw new InvalidOperationException();
                        explicitChallenge = true; captchaState();
                        try { result = await openPopup(value.GetProperty("url").GetString()!, true, version); }
                        finally { explicitChallenge = false; captchaState(); }
                        break;
                    default: throw new FormatException();
                }
                if (current() && version == generation) { try { reply(JsonSerializer.Serialize(new { context = view.Context, nonce, reply = id, value = result })); } catch { } }
            }
            catch { if (current() && version == generation && id.Length == 32) { try { reply(JsonSerializer.Serialize(new { context = view?.Context, nonce, reply = id, error = true })); } catch { } } }
        }
        void configure(CoreWebView2 core, bool main, int version, bool initialBlank = false)
        {
            bool blankAllowed = initialBlank;
            core.Settings.AreDevToolsEnabled = false; core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreHostObjectsAllowed = false; core.Settings.IsWebMessageEnabled = view != null;
            core.Settings.IsPasswordAutosaveEnabled = false; core.Settings.IsGeneralAutofillEnabled = false; core.Settings.AreDefaultScriptDialogsEnabled = false;
            core.DownloadStarting += (_, args) => args.Cancel = true;
            core.PermissionRequested += (_, args) => args.State = CoreWebView2PermissionState.Deny;
            void verification(string source, string json)
            {
                if (!current() || version != generation || busyLogout) return;
                var challenge = BrowserCaptcha.Read(source, json, nonce);
                if (challenge != null)
                {
                    string key = (main ? "main:" : "popup:") + challenge.Frame;
                    if (!challenge.Active) captchaFrames.Remove(key);
                    else if (captchaFrames.Count < 32 || captchaFrames.ContainsKey(key)) captchaFrames[key] = (source, challenge);
                    else { failure("Слишком много одновременно открытых проверок ВК. Закройте окно и повторите позже."); return; }
                    revealCaptcha = !state.Failed && captchaFrames.Values.Any(x => x.View.Manual);
                    if (state.Challenge || challenge.Active)
                    {
                        explanation.Text = revealCaptcha ? "Пройдите CAPTCHA на странице ВК. После завершения получение продолжится в этом окне." : "Проверяем CAPTCHA. Если потребуется ручное решение, страница появится здесь.";
                        progress.IsIndeterminate = false;
                    }
                    captchaState(); return;
                }
                string? message = BrowserVerification.Read(source, json, nonce);
                if (message == null) return;
                verificationDetail = message;
                explanation.Text = message;
                progress.IsIndeterminate = false;
                if (message.StartsWith("ВК подтвердил", StringComparison.Ordinal))
                {
                    foreach (var key in captchaFrames.Where(x => x.Value.Source == source).Select(x => x.Key).ToArray()) captchaFrames.Remove(key);
                    revealCaptcha = !state.Failed && captchaFrames.Values.Any(x => x.View.Manual);
                }
                else if (!state.Failed && captchaFrames.Count > 0) revealCaptcha = true;
                captchaState();
            }
            core.WebMessageReceived += (_, args) => verification(args.Source, args.WebMessageAsJson);
            core.FrameCreated += (_, args) => args.Frame.WebMessageReceived += (_, message) => verification(message.Source, message.WebMessageAsJson);
            core.NavigationCompleted += (_, args) =>
            {
                if (!current() || version != generation || args.IsSuccess || args.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled) return;
                string reason = args.WebErrorStatus switch
                {
                    CoreWebView2WebErrorStatus.HostNameNotResolved => "Не удалось найти сервер ВК (DNS).",
                    CoreWebView2WebErrorStatus.Timeout => "Сервер ВК не ответил вовремя.",
                    CoreWebView2WebErrorStatus.CannotConnect => "Не удалось соединиться с сервером ВК.",
                    CoreWebView2WebErrorStatus.ConnectionAborted or CoreWebView2WebErrorStatus.ConnectionReset => "Соединение со страницей ВК прервано.",
                    _ => args.WebErrorStatus.ToString().Contains("Certificate", StringComparison.Ordinal) ? "WebView2 не подтвердил сертификат страницы ВК." : "Не удалось загрузить страницу ВК."
                };
                failure(reason + " Код WebView2: " + args.WebErrorStatus + ". Проверьте сеть или выберите другой способ входа.");
            };
            core.NavigationStarting += (_, args) =>
            {
                if (!current() || version != generation || busyLogout) { args.Cancel = true; return; }
                if (!main && blankAllowed && args.Uri == "about:blank") return;
                blankAllowed = false;
                if (args.Uri.StartsWith("wdtt://return", StringComparison.OrdinalIgnoreCase))
                { args.Cancel = true; try { finishDocument(args.Uri); } catch { failure("Ссылка результата не прошла проверку."); } return; }
                if (!main && view?.Callbacks.Any(expected => BrowserSession.Callback(args.Uri, expected)) == true) { args.Cancel = true; return; }
                if (!BrowserInteraction.TrustedPage(args.Uri)) { args.Cancel = true; failure("Переход за пределы разрешённых страниц заблокирован."); }
            };
            core.NewWindowRequested += async (_, args) =>
            {
                args.Handled = true;
                if (!current() || version != generation || popup != null) return;
                if (args.Uri == "about:blank" && !BrowserSession.SamePage(core.Source, view!.Source) &&
                    !(BrowserInteraction.TrustedPage(core.Source) && BrowserInteraction.ProviderHost(new Uri(core.Source).Host))) return;
                var deferral = args.GetDeferral(); bool assigned = false;
                try
                {
                    await openPopup(args.Uri, false, version, child => { args.NewWindow = child; assigned = true; deferral.Complete(); });
                }
                catch (OperationCanceledException) { }
                catch { if (current() && version == generation) failure("ВК не смог открыть дополнительное окно входа. Можно выбрать резервный вход в приложении."); }
                finally { if (!assigned) { try { deferral.Complete(); } catch { } } }
            };
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += async (_, args) =>
            {
                var deferral = args.GetDeferral();
                try
                {
                    bool callback = view?.Callbacks.Any(expected => BrowserSession.Callback(args.Request.Uri, expected)) == true;
                    if (!current() || version != generation || busyLogout || callback || args.ResourceContext == CoreWebView2WebResourceContext.Document && !(blankAllowed && args.Request.Uri == "about:blank") && !BrowserInteraction.TrustedPage(args.Request.Uri))
                    { args.Response = core.Environment.CreateWebResourceResponse(null!, 403, "Blocked", "Content-Length: 0"); return; }
                    var resource = main ? view?.Resources.FirstOrDefault(item => item.Url == args.Request.Uri) : null;
                    if (resource == null) return;
                    string origin = args.Request.Headers.Contains("Origin") ? args.Request.Headers.GetHeader("Origin") : "";
                    string requestId = args.Request.Headers.Contains("X-WDTT-Request-Id") ? args.Request.Headers.GetHeader("X-WDTT-Request-Id") : "";
                    if (origin != new Uri(view!.Source).GetLeftPart(UriPartial.Authority) || args.Request.Method != "POST" || resource.Once && (state.Failed || !state.Locked || !savedOwner())) throw new InvalidDataException();
                    using var input = args.Request.Content.AsStreamForRead();
                    byte[] body = await BrowserResourceClient.ReadBoundedAsync(input, 32768, phase.Token);
                    var answer = await network.SendAsync(resource, view.Context, requestId, body, phase.Token);
                    if (!current() || version != generation || busyLogout) throw new OperationCanceledException();
                    args.Response = core.Environment.CreateWebResourceResponse(new MemoryStream(answer.Body).AsRandomAccessStream(), answer.Status, "Result", "Content-Type: application/json\r\nCache-Control: no-store");
                }
                catch { args.Response = core.Environment.CreateWebResourceResponse(null!, 409, "Stopped", "Content-Length: 0"); }
                finally { try { deferral.Complete(); } catch { } }
            };
        }
        async Task<string> openPopup(string url, bool challenge, int version, Action<CoreWebView2>? adopt = null)
        {
            bool initialBlank = adopt != null && url == "about:blank";
            if (!current() || popup != null || environment == null || !initialBlank && (!BrowserInteraction.TrustedPage(url) || new Uri(url).Host == "wdttplus.ru")) throw new FormatException();
            var page = new WebView2(); popup = page;
            var completion = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously); popupReply = completion;
            bool returnVisibility = pageVisible; int returnWidth = preferredWidth;
            preferredWidth = 760; size(); present(false); working.Visibility = Visibility.Collapsed;
            area.Children.Add(page); back.Visibility = Visibility.Visible; fallback.Visibility = Visibility.Collapsed;
            try
            {
                await page.EnsureCoreWebView2Async(environment);
                if (!current() || version != generation) throw new OperationCanceledException();
                var core = page.CoreWebView2; configure(core, false, version, initialBlank);
                core.Settings.UserAgent = BrowserSession.MobileUserAgent(core.Settings.UserAgent);
                core.WindowCloseRequested += (_, _) => completion.TrySetResult("");
                core.NavigationStarting += (_, args) =>
                {
                    if (!challenge && view?.Callbacks.Any(expected => BrowserSession.Callback(args.Uri, expected)) == true)
                    { args.Cancel = true; completion.TrySetResult(args.Uri); }
                    else if (!challenge && !compatible && (BrowserSession.IsLanding(args.Uri, target) || BrowserSession.IsMobileHome(args.Uri)))
                    { args.Cancel = true; completion.TrySetResult(""); }
                };
                if (challenge)
                {
                    string proofNonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
                    await core.AddScriptToExecuteOnDocumentCreatedAsync(BrowserSession.ChallengeScript(url, proofNonce));
                    core.WebMessageReceived += (_, args) =>
                    {
                        if (!current() || version != generation || !BrowserSession.SamePage(args.Source, url)) return;
                        try
                        {
                            using var payload = JsonDocument.Parse(args.WebMessageAsJson);
                            if (payload.RootElement.GetProperty("nonce").GetString() != proofNonce) return;
                            string proof = payload.RootElement.GetProperty("proof").GetString()!;
                            if (System.Text.RegularExpressions.Regex.IsMatch(proof, "\\A[A-Za-z0-9._~+/=-]{1,8192}\\z")) completion.TrySetResult(proof);
                        }
                        catch { }
                    };
                }
                await core.AddScriptToExecuteOnDocumentCreatedAsync(BrowserInteraction.CheckboxScript);
                await core.AddScriptToExecuteOnDocumentCreatedAsync(BrowserVerification.Script(nonce));
                await core.AddScriptToExecuteOnDocumentCreatedAsync(BrowserCaptcha.Script(nonce));
                if (adopt != null) adopt(core); else core.Navigate(url);
                return await completion.Task.WaitAsync(TimeSpan.FromMinutes(3), lifetime.Token);
            }
            finally
            {
                area.Children.Remove(page); page.Close();
                foreach (var key in captchaFrames.Keys.Where(x => x.StartsWith("popup:", StringComparison.Ordinal)).ToArray()) captchaFrames.Remove(key);
                captchaState();
                if (ReferenceEquals(popup, page)) { popup = null; popupReply = null; back.Visibility = Visibility.Collapsed; }
                if (current() && version == generation)
                {
                    preferredWidth = returnWidth; present(!state.Failed && returnVisibility); size();
                    if (state.Failed) fallback.Visibility = state.CanFallback ? Visibility.Visible : Visibility.Collapsed;
                }
            }
        }
        async Task render(bool mobile)
        {
            state.RestartPreparation();
            int version = ++generation; cancelPending(); accountAccepted = false; preferredWidth = 760; size();
            captchaFrames.Clear(); runtimeReplies.Clear(); revealCaptcha = false; explicitChallenge = false; captchaState();
            verificationDetail = "";
            lastProgress = DateTimeOffset.UtcNow; preflightExpired = false;
            if (browser != null) { area.Children.Remove(browser); browser.Close(); }
            browser = new WebView2(); area.Children.Insert(0, browser);
            await browser.EnsureCoreWebView2Async(environment);
            if (!current() || version != generation) return;
            var core = browser.CoreWebView2; configure(core, true, version);
            if (desktopAgent.Length == 0) desktopAgent = core.Settings.UserAgent;
            if (storage.LogoutPending) { await core.Profile.ClearBrowsingDataAsync(); storage.CompleteLogout(); }
            if (!current() || version != generation) return;
            core.Settings.UserAgent = mobile ? BrowserSession.MobileUserAgent(desktopAgent) : desktopAgent;
            present(compatible);
            hashProgress.Reset(mobile ? "Подготавливаем вход в ВК…" : "Проверяем сохранённый вход и подготавливаем получение…");
            core.WebMessageReceived += async (_, args) => await message(args.Source, args.WebMessageAsJson, core.PostWebMessageAsJson, version);
            core.FrameCreated += (_, args) =>
            {
                var frame = args.Frame;
                frame.WebMessageReceived += async (_, args) => await message(args.Source, args.WebMessageAsJson, frame.PostWebMessageAsJson, version);
            };
            if (view != null) await core.AddScriptToExecuteOnDocumentCreatedAsync(BrowserSession.BridgeScript(view.Source, view.Context, nonce));
            await core.AddScriptToExecuteOnDocumentCreatedAsync(BrowserInteraction.CheckboxScript);
            await core.AddScriptToExecuteOnDocumentCreatedAsync(BrowserVerification.Script(nonce));
            await core.AddScriptToExecuteOnDocumentCreatedAsync(BrowserCaptcha.Script(nonce));
            bool handoffScheduled = false;
            core.NavigationStarting += (_, args) =>
            {
                if (args.Cancel || !current() || version != generation || state.Failed) return;
                if (mobile && (BrowserSession.IsLanding(args.Uri, target) || BrowserSession.IsMobileHome(args.Uri)))
                {
                    // Login is mobile; the same profile's authenticated cookies
                    // then serve the hidden Bridge container, as on Android.
                    // Stop before the mobile Mini App can run. Open only the
                    // exact server target in a new, initially unloaded renderer.
                    args.Cancel = true;
                    if (handoffScheduled || state.Locked) return;
                    handoffScheduled = true; present(false);
                    DispatcherQueue.TryEnqueue(async () =>
                    {
                        if (!current() || version != generation || state.Failed || state.Locked) return;
                        try { await render(false); }
                        catch { if (current()) failure("Не удалось подготовить получение после входа. Выберите резервный вход в приложении."); }
                    });
                    return;
                }
                if (!compatible)
                {
                    bool authentication = BrowserSession.IsAuthenticationPage(args.Uri);
                    present(authentication);
                    if (authentication) hashProgress.Message("Проверяем сохранённый вход в ВК. Если потребуется вход, форма откроется в этом окне.", true);
                }
            };
            core.NavigationCompleted += (_, args) =>
            {
                if (!current() || version != generation) return;
                progress.IsIndeterminate = false;
            };
            logout.IsEnabled = true;
            core.Navigate(mobile && launch.EmbeddedFallback.Length > 0 ? launch.EmbeddedFallback : target);
        }
        accept.Click += (_, _) => accountReply?.TrySetResult("continue");
        back.Click += (_, _) => popupReply?.TrySetCanceled();
        fallback.Click += (_, _) => { if (current() && state.CanFallback && popup == null) { outcome = BrowserOutcome.SafeFallback; dialog.Hide(); } };
        logout.Click += async (_, _) =>
        {
            if (!current() || busyLogout || browser?.CoreWebView2 == null) return;
            bool cleared = false;
            busyLogout = true; logout.IsEnabled = false; fallback.Visibility = Visibility.Collapsed;
            try
            {
                storage.BeginLogout(); ++generation; cancelPending();
                // Stop every renderer before clearing: a late page must never
                // write cookies/storage back after the clear has completed.
                if (state.Locked) phase.Cancel();
                if (popup != null) { area.Children.Remove(popup); popup.Close(); popup = null; }
                area.Children.Remove(browser); browser.Close(); browser = null;
                var cleanup = new WebView2(); area.Children.Add(cleanup);
                try { await cleanup.EnsureCoreWebView2Async(environment); await cleanup.CoreWebView2.Profile.ClearBrowsingDataAsync(); storage.CompleteLogout(); cleared = true; }
                finally { area.Children.Remove(cleanup); cleanup.Close(); }
                if (!current()) return;
                if (state.Locked) { outcome = BrowserOutcome.Stopped; dialog.Hide(); return; }
                busyLogout = false; explanation.Text = "Вы вышли из ВК только в этом VPN-профиле. Можно войти снова.";
                await render(!compatible);
            }
            catch { if (current()) { explanation.Text = "Выход не завершён. Закройте окно и откройте вход снова — очистка будет выполнена до загрузки страницы."; outcome = BrowserOutcome.Stopped; } }
            finally { if (current() && cleared) { busyLogout = false; logout.IsEnabled = true; } }
        };
        var expiry = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        expiry.Tick += (_, _) =>
        {
            if (!current() || !savedOwner() || launch.CompletionExpires > 0 && launch.CompletionExpires <= DateTimeOffset.UtcNow.ToUnixTimeSeconds()) { dialog.Hide(); return; }
            if (state.Challenge)
            {
                captchaState();
                if (!state.Failed && captchaSince is { } since && DateTimeOffset.UtcNow - since >= TimeSpan.FromMinutes(3))
                    failure("Время ожидания CAPTCHA истекло. Получение остановлено; новые запросы автоматически не отправляются.");
            }
            if (!compatible && !state.Failed && !state.Challenge && !pageVisible && !preflightExpired && state.CanFallback && popup == null && accountPanel.Visibility != Visibility.Visible && DateTimeOffset.UtcNow - lastProgress >= TimeSpan.FromSeconds(30))
            {
                preflightExpired = true;
                failure("ВК долго не подтверждает вход. Можно выбрать резервный вход в приложении; внешний браузер автоматически не открывается.");
            }
        };
        dialog.Opened += async (_, _) =>
        {
            // The HTML page owns wheel/touch scrolling. Do not put its native
            // viewport inside WinUI's second scrolling surface.
            var elements = new Stack<DependencyObject>(); elements.Push(dialog);
            while (elements.TryPop(out var element))
            {
                if (element is ScrollViewer { Name: "ContentScrollViewer" } scroll)
                { scroll.VerticalScrollMode = ScrollMode.Disabled; scroll.HorizontalScrollMode = ScrollMode.Disabled; }
                if (element is FrameworkElement { Name: "Title" } title) titlePart = title;
                if (element is FrameworkElement { Name: "CommandSpace" } commands) commandPart = commands;
                for (int i = 0; i < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(element); i++)
                    elements.Push(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(element, i));
            }
            dialog.LayoutUpdated += measured; measured(null, EventArgs.Empty);
            xamlRoot.Changed += resized; size();
            expiry.Start();
            try
            {
                environment = await CoreWebView2Environment.CreateWithOptionsAsync(null, storage.Folder, new CoreWebView2EnvironmentOptions());
                if (current()) await render(!compatible && launch.EmbeddedFallback.Length > 0);
            }
            catch { if (current()) failure("Окно не запустилось. Проверьте Microsoft Edge WebView2 или выберите другой способ."); }
        };
        try { await dialog.ShowAsync(); }
        finally { state.Close(); ++generation; expiry.Stop(); xamlRoot.Changed -= resized; dialog.LayoutUpdated -= measured; lifetime.Cancel(); phase.Cancel(); cancelPending(); browser?.Close(); popup?.Close(); accountName.Text = ""; }
        if (document != null && !closing && savedOwner() && profiles.SelectedSlot == slot && profiles.Profiles[slot].Binding == binding && profiles.Profiles[slot].BrowserId == owner)
        {
            // A page callback is a wake-up signal, never authority to import
            // an arbitrary document into another profile. Resolve this action's
            // bound completion capability and enforce the normal update rules.
            if (launch.CompletionKey.Length == 0) throw new ProfileEditException("Сервис не выдал проверку результата. Откройте получение результата из профиля.");
            string result = await ManagedCallAsync(token => managed.CompleteAsync(slot, launch, token, browserOwner: owner));
            ReloadAfterManaged();
            if (result == "ready") { if (ReferenceEquals(pendingManagedLaunch, launch)) pendingManagedLaunch = null; notice.Text = "ВК-хеши сохранены в выбранный VPN-профиль."; }
            else notice.Text = "Результат пока не готов. Нажмите «Проверить готовность» в этом профиле.";
        }
        else if (outcome != BrowserOutcome.SafeFallback)
        {
            if (!state.Locked && ReferenceEquals(pendingManagedLaunch, launch)) pendingManagedLaunch = null;
            notice.Text = state.Locked ? "Получение прервано. Нажмите «Проверить готовность» для уже начатой операции. Новые звонки автоматически не создаются." :
                state.Failed ? explanation.Text + " Откройте «Настроить VK-хеши», чтобы выбрать способ заново." : "Вход закрыт до получения хешей. Продолжить можно кнопкой «Настроить VK-хеши».";
        }
        return outcome;
    }
}
