using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tarvis.Admin;
using Tarvis.Core;

namespace Tarvis.App;

internal sealed partial class MainWindow
{
    private ServerDeploy Deployment => new(new SshDeployTransport(), admin);
    private DeployInspection? lastDeploymentInspection;
    private DateTimeOffset lastDeploymentChecked;
    private DeployProgress? deploymentProgress;

    private async Task<DeployInspection> ReadDeploymentAsync(ServerAccess access, bool allowRecent, CancellationToken token)
    {
        if (allowRecent && lastDeploymentInspection is { } cached && DateTimeOffset.UtcNow - lastDeploymentChecked < TimeSpan.FromSeconds(30) && ServerDeploy.MatchesTarget(access, cached)) return cached;
        var result = await Deployment.InspectAsync(access, token);
        RememberDeployment(result); return result;
    }
    private void RememberDeployment(DeployInspection result)
    { lastDeploymentInspection = result; lastDeploymentChecked = DateTimeOffset.UtcNow; }
    private static FrameworkElement DeploymentInformation(ServerAccess access, DeployInspection value, string? newHash = null)
    {
        var panel = new StackPanel { Spacing = 14 };
        string title = value.Owner switch { "empty" => "Сервер готов к первой установке", "preserved" => "Найдены сохранённые данные TARVIS", "unknown" => "Установка требует отдельной проверки", _ when value.Transaction != "none" => "Есть незавершённая операция", _ when value.Active => "TARVIS установлен и служба работает", _ => "TARVIS установлен, служба остановлена" };
        panel.Children.Add(new InfoBar { IsOpen = true, IsClosable = false, Title = title,
            Severity = value.Owner == "unknown" || value.Transaction != "none" ? InfoBarSeverity.Warning : value.Owner == "empty" ? InfoBarSeverity.Informational : InfoBarSeverity.Success });
        panel.Children.Add(InformationRows(("Сервер", $"{access.Host}:{access.Port}"),
            ("Система", "Linux · x86-64"),
            ("Версия TARVIS", value.Version == "unknown" ? "Не установлена или не определена" : value.Version),
            ("Служба", value.Owner is "empty" or "preserved" ? "Не установлена" : value.Active ? "Работает" : "Остановлена"),
            ("Автозапуск службы", value.Owner is "empty" or "preserved" ? "Не настроен" : value.Enabled ? "Включён" : "Выключен"),
            ("Управление", value.Owner switch { "app" => "TARVIS · Android и Windows", "legacy" => "Совместимая установка приложения", "preserved" => "Сохранённые данные приложения", "standalone" => "Ручной установщик Linux", "empty" => "Первая установка", _ => "Владелец не подтверждён" }),
            ("Незавершённая операция", value.TransactionText)));
        if (newHash != null)
            panel.Children.Add(InformationRows(("Версия в приложении", DeployContract.ServerVersionText),
                ("Файл сервера", value.BinaryHash == newHash ? "Совпадает с установленным" : value.BinaryHash == "none" ? "Будет установлен" : "Будет заменён")));
        panel.Children.Add(Details("Технические сведения", InformationRows(("SHA-256 сервера", value.BinaryHash),
            ("SHA-256 службы", value.UnitHash)), newHash == null ? Paragraph("Проверены SSH-доступ, совместимость системы и состояние установки. Интернет-трафик этой проверкой не измеряется.") : Selectable("SHA-256 файла из приложения: " + newHash)));
        return panel;
    }
    private async Task InspectDeploymentAsync()
    {
        using var cancel = new CancellationTokenSource(); serverCancellation = cancel;
        try
        {
            notice.Text = "Проверяем систему и установку TARVIS на сервере…";
            var access = ServerTarget(); var result = await ReadDeploymentAsync(access, false, cancel.Token);
            ShowSuccess("Состояние установки проверено.");
            RecordJournalSuccess("Состояние установки сервера проверено.");
            await Dialog("Состояние сервера", DeploymentInformation(access, result), preferredWidth: 640).ShowAsync();
        }
        finally { serverCancellation = null; }
    }
    private async Task DeployServerAsync()
    {
        var access = ServerTarget();
        int configuredSlot = profiles.SelectedSlot;
        long configuredRevision = profiles.StorageRevision;
        var botAdmin = new TextBox { Header = "Telegram ID владельца", Text = access.BotAdminId, MaxLength = 19,
            PlaceholderText = "Числовой ID вашей учётной записи", IsSpellCheckEnabled = false, IsTextPredictionEnabled = false };
        var botToken = new SecretBox { Header = "Токен бота от BotFather", Password = access.BotToken, MaxLength = 256 };
        var botAction = new ComboBox { Header = "Telegram-бот сервера", ItemsSource = new[] { "Не менять", "Настроить", "Отключить" }, SelectedIndex = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch };
        using var cancel = new CancellationTokenSource(); serverCancellation = cancel;
        try
        {
            notice.Text = "Готовим план установки или обновления…";
            var plan = await ReadDeploymentAsync(access, true, cancel.Token);
            if (!plan.MayDeploy) throw new ProfileEditException(plan.Describe() + "\nДля ручной установки сначала передайте управление через handoff-android в установщике Linux. Неизвестную установку приложение не изменяет. Для незавершённой операции используйте восстановление; более новую версию сервера обновляйте актуальным приложением.");
            DeployBundle bundle;
            try { bundle = DeployBundle.Load(Path.Combine(AppContext.BaseDirectory, "deploy")); }
            catch { throw new ProfileEditException("Проверенный файл сервера отсутствует в этой сборке. Восстановите приложение через полный установщик Windows."); }
            bool fresh = plan.Owner == "empty";
            string action = fresh ? "Установить" : plan.Owner == "preserved" ? "Восстановить с сохранением" : "Обновить с сохранением";
            var panel = new StackPanel { Spacing = 14 };
            panel.Children.Add(InformationRows(("Сервер", $"{access.Host}:{access.Port}"),
                ("Версия TARVIS", $"{(plan.Version == "unknown" ? "Не установлена" : plan.Version)} → {DeployContract.ServerVersionText}"),
                ("Состояние", plan.Owner == "empty" ? "Первая установка · Linux x86-64" : $"Служба {(plan.Active ? "работает" : "остановлена")}; автозапуск {(plan.Enabled ? "включён" : "выключен")}")));
            var preserve = new RadioButton { Content = action, IsChecked = true, GroupName = "DeploymentMode" };
            var reset = new RadioButton { Content = "Полная переустановка", GroupName = "DeploymentMode" };
            if (plan.MayReinstall) { panel.Children.Add(preserve); panel.Children.Add(reset); }
            var retained = new StackPanel { Spacing = 12 };
            retained.Children.Add(Paragraph(plan.Owner == "preserved" ? "Служба TARVIS будет восстановлена для сохранённых данных." : "Работающая служба временно остановится и после проверки вернётся в прежнее состояние."));
            retained.Children.Add(InformationRows(("Сохранятся", "Клиенты, доступы, устройства, трафик, ключи, порты, DNS, настройки выхода и резервные копии"),
                ("Защита данных", "Полная страховочная копия; при ошибке — возврат прежнего состояния")));
            if (!fresh) panel.Children.Add(retained);
            var settings = new StackPanel { Spacing = 12, Visibility = fresh ? Visibility.Visible : Visibility.Collapsed };
            var dtlsPort = PortBox("DTLS · UDP", 56000); var wgPort = PortBox("WireGuard · UDP", 56001);
            var dns = new TextBox { Header = "DNS", Text = "1.1.1.1,8.8.8.8" };
            if (!fresh)
                settings.Children.Add(new InfoBar { IsOpen = true, IsClosable = false, Severity = InfoBarSeverity.Warning,
                    Title = "Старые подключения перестанут работать",
                    Message = "Будут удалены клиенты, привязки устройств, трафик, ключи, настройки и копии внутри TARVIS. После установки потребуется заново получить параметры владельца и выдать клиентам новые подключения. Полная проверенная копия прежней установки сохранится отдельно на сервере." });
            settings.Children.Add(Paragraph("Проверьте новые порты и DNS. Главный пароль TARVIS берётся из сохранённого доступа к серверу."));
            settings.Children.Add(FormColumns(dtlsPort, wgPort)); settings.Children.Add(dns);
            Help(dns, "DNS преобразует названия сайтов в IP-адреса. Укажите до четырёх DNS IPv4 через запятую.");
            settings.Children.Add(Details("Изменения в системе", Paragraph("Устанавливаются /usr/local/bin/wdtt-server, wdtt.service и /etc/wdtt. Сервер создаёт wdtt0, включает IPv4 forwarding и собственные правила NAT/FORWARD и доступа к портам. Нужны systemd, ip, iptables и Python 3; приложение не устанавливает пакеты Linux. Состояние службы и её автозапуска при переустановке сохраняется.")));
            panel.Children.Add(settings);
            var botFields = new StackPanel { Spacing = 12, Visibility = Visibility.Collapsed };
            botFields.Children.Add(botAdmin); botFields.Children.Add(botToken);
            var botNotice = new InfoBar { IsOpen = false, IsClosable = false, Severity = InfoBarSeverity.Warning,
                Title = "Бот будет отключён после подтверждения плана",
                Message = "ID владельца и токен будут удалены из настроек сервера. VPN, клиенты и ключи WireGuard сохранятся при обновлении с сохранением. Для повторного включения выберите «Настроить» и введите реквизиты." };
            panel.Children.Add(FormSection("Telegram-бот сервера · необязательно",
                "Управляет пользователями вашего сервера через Telegram. «Не менять» и пустые поля сохраняют настройки на сервере. Для отключения выберите отдельное действие «Отключить».",
                botAction, botFields, botNotice, Paragraph("Реквизиты хранятся в защищённом хранилище профиля. После настройки откройте своего бота в Telegram и нажмите «Запустить».")));
            panel.Children.Add(Details("Технические сведения", InformationRows(("Файл сервера", plan.BinaryHash == bundle.Hash ? "Совпадает с установленным" : "Будет установлен из приложения")), Selectable("SHA-256: " + bundle.Hash)));
            var validation = Paragraph(""); validation.Visibility = Visibility.Collapsed; panel.Children.Add(validation);
            bool Reinstall() => !fresh && reset.IsChecked == true;
            ServerBotSettings ReadBot() => botAction.SelectedIndex switch
            {
                1 => new(botAdmin.Text, botToken.Password),
                2 => new(disable: true),
                _ => new()
            };
            void Validate()
            {
                if (fresh || Reinstall()) ServerDeploy.ValidateSettings(Port(dtlsPort), Port(wgPort), access.Port, dns.Text);
                ReadBot().Validate();
            }
            var dialog = Dialog(fresh ? "Установка TARVIS" : "Установка и обновление", panel, fresh ? null : action, preferredWidth: 680);
            dialog.CloseButtonText = "Отмена";
            bool confirmed = false;
            HoldToConfirmButton? hold = null;
            botAction.SelectionChanged += (_, _) =>
            {
                hold?.Cancel(); validation.Visibility = Visibility.Collapsed;
                botFields.Visibility = botAction.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
                botNotice.IsOpen = botAction.SelectedIndex == 2;
            };
            if (fresh || plan.MayReinstall)
            {
                hold = new(this, fresh ? "Установить TARVIS" : "Переустановить с удалением данных", () =>
                {
                    if (!fresh && !Reinstall()) return false;
                    try { Validate(); validation.Visibility = Visibility.Collapsed; return true; }
                    catch (ProfileEditException error) { validation.Text = error.Message; validation.Visibility = Visibility.Visible; return false; }
                }, () => { confirmed = true; dialog.Hide(); });
                hold.Visibility = fresh ? Visibility.Visible : Visibility.Collapsed;
                panel.Children.Add(hold);
                dtlsPort.ValueChanged += (_, _) => hold.Cancel(); wgPort.ValueChanged += (_, _) => hold.Cancel(); dns.TextChanged += (_, _) => hold.Cancel();
                botAdmin.TextChanged += (_, _) => hold.Cancel(); botToken.PasswordChanged += (_, _) => hold.Cancel();
            }
            void ModeChanged()
            {
                hold?.Cancel(); validation.Visibility = Visibility.Collapsed;
                bool replace = Reinstall();
                settings.Visibility = replace ? Visibility.Visible : Visibility.Collapsed;
                retained.Visibility = replace ? Visibility.Collapsed : Visibility.Visible;
                if (hold != null) hold.Visibility = replace ? Visibility.Visible : Visibility.Collapsed;
                dialog.PrimaryButtonText = replace ? "" : action;
            }
            reset.Checked += (_, _) => ModeChanged(); preserve.Checked += (_, _) => ModeChanged();
            dialog.PrimaryButtonClick += (_, e) =>
            {
                if (Reinstall()) { e.Cancel = true; return; }
                try { Validate(); validation.Visibility = Visibility.Collapsed; }
                catch (ProfileEditException error) { e.Cancel = true; validation.Text = error.Message; validation.Visibility = Visibility.Visible; }
            };
            try { var choice = await dialog.ShowAsync(); confirmed = confirmed || (!Reinstall() && choice == ContentDialogResult.Primary); }
            finally { hold?.Dispose(); }
            bool reinstall = Reinstall();
            if (!confirmed) { notice.Text = "Установка отменена. Данные сервера не менялись."; return; }
            cancel.Token.ThrowIfCancellationRequested();
            var bot = ReadBot(); bot.Validate();
            if (profiles.SelectedSlot != configuredSlot || profiles.StorageRevision != configuredRevision) throw new ProfileConflictException();
            // Persist only after the plan is confirmed, before any server change.
            // Keep the detached access/inspection pair for this exact operation.
            if (bot.HasValues)
            {
                var candidate = ProfileEdits.Clone(profiles);
                candidate.Profiles[configuredSlot].Server!.BotAdminId = bot.AdminId;
                candidate.Profiles[configuredSlot].Server!.BotToken = bot.Token;
                Commit(candidate);
            }
            bool applying = true;
            var observer = new Progress<DeployProgress>(value => DispatcherQueue.TryEnqueue(() =>
            {
                if (closing || !applying || serverCancellation != cancel) return;
                deploymentProgress = value;
                notice.Text = value.Message + (value.Percent > 0 ? $" · {value.Percent}%" : "…");
                ShowOperationProgress(true);
            }));
            DeployInspection completed;
            try { completed = await serverMutations.RunAsync(() => Deployment.ApplyAsync(access, plan, bundle, Port(dtlsPort), Port(wgPort), access.Port, dns.Text, cancel.Token, observer, reinstall, bot)); }
            catch { lastDeploymentInspection = null; throw; }
            finally { applying = false; deploymentProgress = null; ClearBackupView(); }
            string? localBotNotice = null;
            if (bot.Disable)
            {
                // Clear the cached credentials only after the server confirms the
                // operation. A failed/cancelled update must keep them available.
                try
                {
                    var candidate = ProfileEdits.Clone(profiles);
                    var saved = candidate.Profiles[configuredSlot].Server;
                    if (saved == null || !ServerDeploy.MatchesTarget(saved, completed)) throw new ProfileConflictException();
                    saved.BotAdminId = ""; saved.BotToken = ""; Commit(candidate);
                }
                catch (Exception error) when (error is ProfileEditException or IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
                { localBotNotice = "Бот отключён на сервере, но локальные реквизиты не удалось очистить. Проверьте их перед повторной настройкой бота."; }
                RecordJournalSuccess("Telegram-бот сервера отключён; запись настроек проверена.");
            }
            RememberDeployment(completed);
            ShowSuccess(reinstall ? "Переустановка завершена. Получите новые параметры владельца и подключения клиентов." : fresh ? "TARVIS установлен. Служба и доступ к управлению проверены." : "Обновление завершено. Данные сохранены, состояние службы проверено.");
            RecordJournalSuccess(reinstall ? "Полная переустановка сервера завершена; прежние данные сохранены в страховочной копии." : fresh ? "TARVIS установлен и проверен." : "Сервер обновлён с сохранением данных.");
            var information = new StackPanel { Spacing = 14 };
            information.Children.Add(DeploymentInformation(access, completed, bundle.Hash));
            information.Children.Add(Paragraph(bot.Disable ? "Telegram-бот отключён. ID владельца и токен удалены из настроек сервера; результат проверен." : bot.HasValues
                ? "Настройки Telegram-бота записаны на сервер и проверены. Откройте своего бота в Telegram и нажмите «Запустить». Доступность Telegram и действительность токена этой проверкой не подтверждаются."
                : "Настройки Telegram-бота сохранены. Если на чистом сервере бот не был настроен, он остаётся выключенным."));
            if (localBotNotice != null) information.Children.Add(Paragraph(localBotNotice));
            await Dialog("Установка завершена", information, preferredWidth: 640).ShowAsync();
        }
        finally { botToken.Password = ""; botAdmin.Text = ""; deploymentProgress = null; serverCancellation = null; }
    }
    private static int Port(NumberBox field) => double.IsFinite(field.Value) && field.Value == Math.Truncate(field.Value) && field.Value is >= 1 and <= 65535
        ? checked((int)field.Value) : throw new ProfileEditException("Порты должны быть целыми числами от 1 до 65535.");
    private async Task RecoverDeploymentAsync()
    {
        var access = ServerTarget(); var plan = await Deployment.InspectAsync(access);
        if (plan.Transaction == "none") throw new ProfileEditException("Незавершённая операция не найдена.");
        bool finalize = plan.Transaction == "committed";
        bool legacy = plan.Transaction == "invalid";
        bool canKeep = plan.Owner == "app" && plan.Version == DeployContract.ServerVersionText && plan.Active &&
            plan.Transaction is "invalid" or "prepared" or "applying" or "rolling_back";
        if (legacy && !canKeep) throw new ProfileEditException("Копия не прошла проверку. Автоматическое восстановление и удаление запрещены; нужна ручная проверка по SSH.");
        var dialog = Dialog(finalize ? "Завершить проверенную операцию?" : "Восстановление установки", Paragraph(plan.Describe() +
            (legacy ? "\nМожно проверить работающий сервер и сохранить отдельно только старую копию незавершённой подготовки. Повреждённая или неизвестная структура не будет изменена." :
             finalize ? "\nПроверенная копия будет сохранена отдельно без изменения установки." :
             "\nВосстановление вернёт прежние файлы и настройки. Если текущий сервер уже работает, можно проверить его и оставить; страховочная копия сохранится отдельно.")),
            legacy ? null : finalize ? "Завершить" : "Восстановить", preferredWidth: 640);
        if (canKeep) dialog.SecondaryButtonText = "Оставить текущее";
        dialog.CloseButtonText = "Отмена";
        var choice = await dialog.ShowAsync();
        if (choice == ContentDialogResult.None) return;
        bool keep = choice == ContentDialogResult.Secondary;
        using var cancel = new CancellationTokenSource(); serverCancellation = cancel;
        try { notice.Text = keep ? "Проверяем текущую установку и сохраняем копию отдельно…" : "Восстанавливаем состояние установки…"; await serverMutations.RunAsync(async () => { if (keep) await Deployment.KeepCurrentAsync(access, legacy, cancel.Token); else await Deployment.RecoverAsync(access, finalize, cancel.Token); return true; }); await InspectDeploymentAsync(); ShowSuccess(keep ? "Текущая установка сохранена. Страховочная копия находится отдельно." : "Восстановление подтверждено сервером."); }
        finally { serverCancellation = null; }
    }
}
