using Microsoft.UI.Xaml;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using Tarvis.Core;
using Tarvis.Protocol;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private string lastAutomaticCaptcha = "";
    private Task OpenCaptchaAsync() => OpenCaptchaCoreAsync(false);
    private async Task TryAutomaticCaptchaAsync()
    {
        if (closing || busy || !AppWindow.IsVisible || snapshot?.PendingCaptchas is not > 0) return;
        await RunAsync(() => OpenCaptchaCoreAsync(true), "Открыть CAPTCHA");
    }
    private async Task OpenCaptchaCoreAsync(bool automaticOnly)
    {
        var response = await client.CallAsync(new() { Operation = "captcha" });
        Update(response);
        if (!response.Ok) throw new ProfileEditException(StatusText.Error(response.Code));
        if (response.Prompt is not { } prompt || prompt.ExpiresAt <= DateTimeOffset.UtcNow.ToUnixTimeSeconds())
        {
            if (automaticOnly) return;
            if (snapshot?.State == "user_interaction_required")
                ShowConnectionNotice(new(ConnectionPresentation.Summary(snapshot), "warning"), snapshot.Slot);
            else notice.Text = "Сейчас нет активного окна CAPTCHA. Состояние обновлено; повторно открывать завершённую проверку не нужно.";
            return;
        }
        if (!CaptchaInteraction.TrustedUri(prompt.Url)) throw new ProfileEditException("Адрес CAPTCHA не прошёл проверку. Окно не открыто.");
        bool checking = HashCheckPresentation.HasResults(snapshot);
        if (automaticOnly && (prompt.Mode != "auto" || lastAutomaticCaptcha == $"{prompt.InstanceId}|{prompt.RequestId}")) return;
        if (prompt.Mode == "auto") lastAutomaticCaptcha = $"{prompt.InstanceId}|{prompt.RequestId}";
        string? result = await ShowCaptchaDialogAsync(prompt,
            () => snapshot == null || snapshot.InstanceId == prompt.InstanceId && snapshot.Generation == prompt.Generation && snapshot.State is not ("disconnected" or "error" or "waiting_network" or "suspended"),
            new WebView2());
        var answer = new CaptchaAnswer { InstanceId = prompt.InstanceId, Generation = prompt.Generation, RequestId = prompt.RequestId,
            Result = result ?? "error:cancelled" };
        var replied = await client.CallAsync(new() { Operation = "captcha_result", Captcha = answer });
        answer.Result = "";
        if (!replied.Ok) throw new ProfileEditException(checking ? "Запрос CAPTCHA уже завершился или проверка хешей остановилась. Старый ответ не применён." : "Запрос CAPTCHA уже завершился или подключение изменилось. Старый ответ не применён.");
        notice.Text = CaptchaInteraction.ContinuesAutomaticChain(result ?? "") ? "Оконная проверка не завершилась. Продолжается автоматическая цепочка CAPTCHA." :
            result != null ? checking ? "Ответ CAPTCHA передан текущей проверке VK-хешей." : "Ответ CAPTCHA передан текущему подключению." :
            checking ? "CAPTCHA и проверка VK-хешей отменены." : "CAPTCHA и подключение отменены.";
        await PollAsync();
    }

    private async Task<string?> ShowCaptchaDialogAsync(CaptchaPrompt prompt, Func<bool> isCurrent, WebView2 browser)
    {
        browser.Width = 480; browser.Height = 400;
        bool automatic = prompt.Mode == "auto";
        bool checking = HashCheckPresentation.HasResults(snapshot);
        string operation = checking ? "проверку VK-хешей" : "подключение";
        var explanation = Paragraph((automatic ? "ВК проверяет CAPTCHA. При необходимости будет предложен ручной способ. " : "Выполните CAPTCHA на странице ВК. ") +
            "Закрытие окна отменит " + operation + ". Данные этого окна не сохраняются в профиле TARVIS.");
        var panel = new StackPanel { Spacing = 8 }; panel.Children.Add(explanation); panel.Children.Add(browser);
        var dialog = Dialog(checking ? "CAPTCHA · Проверка VK-хешей" : "CAPTCHA", panel); dialog.CloseButtonText = checking ? "Отменить проверку" : "Отменить подключение";
        string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tarvis", "captcha-" + Guid.NewGuid().ToString("N"));
        var success = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool closed = false, initialized = false;
        long automaticDeadline = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 18;
        using var lifetime = new CancellationTokenSource();
        var expiry = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        expiry.Tick += (_, _) =>
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (automatic && now >= automaticDeadline && isCurrent()) { success.TrySetResult("error:auto_no_result"); dialog.Hide(); }
            else if (prompt.ExpiresAt <= now || !isCurrent()) dialog.Hide();
        };
        dialog.Opened += async (_, _) =>
        {
            // Срок действует и во время инициализации браузера или её ошибки.
            expiry.Start();
            try
            {
                var environment = await CoreWebView2Environment.CreateWithOptionsAsync(null, folder, new CoreWebView2EnvironmentOptions());
                if (closed) return;
                var options = environment.CreateCoreWebView2ControllerOptions(); options.IsInPrivateModeEnabled = true;
                await browser.EnsureCoreWebView2Async(environment, options);
                if (closed) return;
                initialized = true;
                var core = browser.CoreWebView2;
                core.Settings.AreDevToolsEnabled = false; core.Settings.AreDefaultContextMenusEnabled = false;
                core.Settings.AreHostObjectsAllowed = false; core.Settings.AreDefaultScriptDialogsEnabled = false;
                core.Settings.IsPasswordAutosaveEnabled = false; core.Settings.IsGeneralAutofillEnabled = false;
                // NavigationStarting отменяет переход, но WebView2 может заранее
                // отправить GET. Документы чужих страниц/фреймов получают локальный
                // ответ до сети; ресурсы разрешённых страниц остаются доступны.
                core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.Document);
                core.WebResourceRequested += (_, args) =>
                {
                    if (!CaptchaInteraction.TrustedUri(args.Request.Uri))
                    {
                        args.Response = core.Environment.CreateWebResourceResponse(null!, 403, "Blocked", "Content-Length: 0");
                        explanation.Text = "Переход за пределы страниц CAPTCHA заблокирован.";
                    }
                };
                core.NavigationStarting += (_, args) =>
                {
                    if (!CaptchaInteraction.TrustedUri(args.Uri)) { args.Cancel = true; explanation.Text = "Переход за пределы страниц CAPTCHA заблокирован."; }
                };
                core.NewWindowRequested += (_, args) => args.Handled = true;
                core.DownloadStarting += (_, args) => args.Cancel = true;
                core.PermissionRequested += (_, args) => args.State = CoreWebView2PermissionState.Deny;
                if (automatic) await core.AddScriptToExecuteOnDocumentCreatedAsync(BrowserInteraction.CheckboxScript);
                core.WebResourceResponseReceived += async (_, args) =>
                {
                    string uri = args.Request.Uri;
                    if (closed || !CaptchaInteraction.TrustedUri(uri) || new Uri(uri).AbsolutePath != "/method/captchaNotRobot.check") return;
                    try
                    {
                        using var content = (await args.Response.GetContentAsync()).AsStreamForRead();
                        using var memory = new MemoryStream(); byte[] buffer = new byte[4096];
                        try
                        {
                            int count;
                            while ((count = await content.ReadAsync(buffer, lifetime.Token)) != 0)
                            {
                                if (memory.Length + count > 64 * 1024) return;
                                memory.Write(buffer, 0, count);
                            }
                            string? result = CaptchaInteraction.ReadSuccess(uri, memory.GetBuffer().AsMemory(0, checked((int)memory.Length)));
                            if (!closed && result != null && success.TrySetResult(result)) dialog.Hide();
                        }
                        finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(buffer); System.Security.Cryptography.CryptographicOperations.ZeroMemory(memory.GetBuffer()); }
                    }
                    catch { /* Сырые страницы и ответы провайдера не становятся журналом. */ }
                };
                core.Navigate(prompt.Url);
            }
            catch { if (!closed) { explanation.Text = "Не удалось запустить браузер CAPTCHA. Требуется установленная среда Microsoft Edge WebView2."; } }
        };
        try { await dialog.ShowAsync(); }
        finally
        {
            closed = true; lifetime.Cancel(); expiry.Stop();
            try { if (initialized) await browser.CoreWebView2.Profile.ClearBrowsingDataAsync(); } catch { }
            browser.Close();
            try { if (Directory.Exists(folder) && (File.GetAttributes(folder) & FileAttributes.ReparsePoint) == 0) Directory.Delete(folder, true); } catch { }
        }
        return success.Task.IsCompletedSuccessfully ? success.Task.Result : null;
    }
}
