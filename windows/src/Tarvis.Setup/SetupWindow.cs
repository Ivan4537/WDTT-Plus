using System.ComponentModel;
using System.Diagnostics;

namespace Tarvis.Setup;

internal sealed class SetupWindow : Form
{
    private readonly SetupColors colors = SetupColors.Read();
    private readonly ToolTip tips = new() { AutoPopDelay = 12000, InitialDelay = 500, ReshowDelay = 150 };
    private readonly SetupPanel viewport = new() { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(28, 20, 28, 20) };
    private readonly TableLayoutPanel content = Column();
    private readonly SetupTable footer = new() { Dock = DockStyle.Bottom, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, RowCount = 1, Padding = new Padding(28, 16, 28, 20) };
    private readonly SetupFlow links = new() { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly SetupFlow actions = new() { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, Margin = Padding.Empty };
    private readonly TableLayoutPanel header;
    private readonly Label heading = TextLabel(18, FontStyle.Bold);
    private readonly Label message = TextLabel();
    private readonly Label transfer = TextLabel(9);
    private readonly ProgressBar progressBar = new() { Dock = DockStyle.Top, Height = 8, AccessibleName = "Ход установки TARVIS", Margin = new Padding(0, 8, 0, 8) };
    private readonly SetupSymbol statusIcon = new() { Symbol = "install", Size = new Size(40, 40), Margin = new Padding(0, 0, 16, 0) };
    private readonly SetupCard status;
    private readonly SetupCard plan;
    private readonly Label planText = TextLabel();
    private readonly Label browserText = TextLabel();
    private bool running;
    private bool measuring;
    private bool completed;
    private bool stackedFooter;
    private Control[] measureLayouts = [];
    private int measuredViewportWidth;
    private bool shown;
    private string currentOperation = "install";
    private CancellationTokenSource? activeDownload;
    private Button? cancelDownload;
    private readonly System.Windows.Forms.Timer sizeTimer = new() { Interval = 16 };
    private readonly Stopwatch sizeClock = new();
    private Rectangle sizeFrom, sizeTarget;
    private double previousFrame;
    private TaskCompletionSource<bool>? sizeCompletion;
    private bool sizingByUser;

    internal int ResultCode { get; private set; } = 1602;

    internal SetupWindow(bool startUpdate = false)
    {
        SuspendLayout();
        DoubleBuffered = true;
        Text = "Установка TARVIS";
        Font = new Font("Segoe UI", 10);
        AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(760, 700); MinimumSize = new Size(620, 200);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = colors.Background; ForeColor = colors.Text;
        using var exeIcon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!); Icon = (Icon?)exeIcon?.Clone();

        header = new SetupTable { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, RowCount = 1, Padding = new Padding(28, 24, 28, 22), BackColor = colors.Surface };
        header.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        using var logo = typeof(Package).Assembly.GetManifestResourceStream("Tarvis.Setup.Logo.png")!;
        using var image = Image.FromStream(logo);
        header.Controls.Add(new PictureBox { Image = new Bitmap(image), SizeMode = PictureBoxSizeMode.Zoom, Size = new Size(64, 64), Margin = new Padding(0, 0, 18, 0), AccessibleName = "TARVIS", TabStop = false }, 0, 0);
        var identity = Column();
        identity.Controls.Add(TextLabel(23, FontStyle.Bold, "TARVIS"));
        var version = TextLabel(10, FontStyle.Regular, $"Версия {Package.Version} · Windows x64 · Ivan4537"); version.ForeColor = colors.Muted;
        identity.Controls.Add(version); header.Controls.Add(identity, 1, 0);

        var stateLayout = new SetupTable { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        stateLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        stateLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); stateLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        stateLayout.Controls.Add(statusIcon, 0, 0);
        var stateText = Column();
        heading.Margin = new Padding(0, 0, 0, 8); message.Margin = new Padding(0, 0, 0, 6);
        transfer.ForeColor = colors.Muted;
        stateText.Controls.Add(heading); stateText.Controls.Add(message); stateText.Controls.Add(progressBar); stateText.Controls.Add(transfer);
        stateLayout.Controls.Add(stateText, 1, 0);
        status = Card(stateLayout);
        var details = Column(); planText.Margin = new Padding(0, 0, 0, 12);
        planText.ForeColor = browserText.ForeColor = colors.Muted;
        details.Controls.Add(planText); details.Controls.Add(browserText);
        plan = DetailCard("install", "Что будет сделано", details);
        plan.Margin = Padding.Empty;
        tips.SetToolTip(browserText, "Microsoft Edge WebView2 нужен для входа ВК и CAPTCHA внутри приложения. Подходящая установленная версия сохраняется. Общий компонент Microsoft не удаляется вместе с TARVIS.");

        content.Controls.Add(status); content.Controls.Add(plan);
        viewport.Controls.Add(content);
        footer.BackColor = colors.Surface;
        footer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.Controls.Add(links, 0, 0); footer.Controls.Add(actions, 1, 0);
        footer.Paint += (_, e) => { using var pen = new Pen(colors.Border); e.Graphics.DrawLine(pen, 0, 0, footer.Width, 0); };
        Controls.Add(viewport); Controls.Add(footer); Controls.Add(header);
        measureLayouts = [this, viewport, content, status, stateLayout, stateText, plan, plan.Controls[0], details, footer, links, actions];
        // Height-only transitions do not change wrapping. Avoid measuring the
        // complete auto-sized table tree on every animation/scrollbar frame.
        viewport.ClientSizeChanged += (_, _) => { if (viewport.Width != measuredViewportWidth) MeasureText(); };
        sizeTimer.Tick += (_, _) => AnimateSize();
        Shown += async (_, _) =>
        {
            shown = true;
            FitState(animate: false);
            if (AcceptButton is Control button) button.Select();
            viewport.AutoScrollPosition = Point.Empty;
            if (startUpdate) await RunOperationAsync("install");
        };
        ResizeBegin += (_, _) => { sizingByUser = true; StopSizeTransition(); };
        ResizeEnd += (_, _) =>
        {
            sizingByUser = false;
            FitState(animate: false);
        };
        Deactivate += (_, _) => StopSizeTransition(finish: true);
        FormClosing += (_, e) =>
        {
            if (!running) return;
            e.Cancel = true;
            if (cancelDownload?.Enabled == true) CancelDownload();
        };
        ShowReady();
        ResumeLayout(performLayout: true);
    }

    private static TableLayoutPanel Column()
    {
        var column = new SetupTable { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, ColumnCount = 1, Margin = Padding.Empty };
        column.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        column.ControlAdded += (_, _) =>
        {
            column.RowCount = column.Controls.Count;
            while (column.RowStyles.Count < column.RowCount) column.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        };
        return column;
    }

    private static Label TextLabel(float size = 10, FontStyle style = FontStyle.Regular, string text = "") => new SetupLabel
    {
        Text = text, AutoSize = true, Dock = DockStyle.Fill, Margin = Padding.Empty,
        Font = new Font("Segoe UI", size, style), UseMnemonic = false
    };

    private SetupCard Card(Control child)
    {
        var card = new SetupCard(colors) { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(20), Margin = new Padding(0, 0, 0, 14) };
        card.Resize += (_, _) => card.Invalidate();
        card.Controls.Add(child); return card;
    }

    private SetupCard DetailCard(string symbol, string title, Control body)
    {
        var detail = Column();
        var caption = new SetupFlow { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Dock = DockStyle.Top, Margin = new Padding(0, 0, 0, 8) };
        caption.Controls.Add(new SetupSymbol { Symbol = symbol, ForeColor = colors.Accent, Size = new Size(20, 24), Margin = new Padding(0, 0, 10, 0) });
        caption.Controls.Add(TextLabel(11, FontStyle.Bold, title));
        detail.Controls.Add(caption); detail.Controls.Add(body);
        return Card(detail);
    }

    private Button MakeButton(string text, string? symbol = null, bool primary = false, bool link = false)
    {
        var button = new Button
        {
            Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(12, 8, 12, 8), Margin = new Padding(0, 0, 8, 0),
            FlatStyle = FlatStyle.Flat, BackColor = primary ? colors.Accent : colors.Surface,
            ForeColor = primary ? colors.OnAccent : link ? colors.Accent : colors.Text,
            UseVisualStyleBackColor = false, TextImageRelation = TextImageRelation.ImageBeforeText,
            ImageAlign = ContentAlignment.MiddleLeft, TextAlign = ContentAlignment.MiddleCenter,
            Cursor = Cursors.Hand, AccessibleName = text
        };
        button.FlatAppearance.BorderColor = colors.Border;
        button.FlatAppearance.BorderSize = link || primary ? 0 : 1;
        button.FlatAppearance.MouseOverBackColor = primary ? colors.AccentHover : colors.Hover;
        button.FlatAppearance.MouseDownBackColor = primary ? colors.AccentPressed : colors.Hover;
        if (symbol != null)
        {
            var icon = SetupSymbol.ImageFor(symbol, primary ? colors.OnAccent : link ? colors.Accent : colors.Muted, Math.Max(16, 18 * DeviceDpi / 96));
            button.Image = icon; button.Disposed += (_, _) => icon.Dispose();
        }
        tips.SetToolTip(button, text switch
        {
            "Закрыть" => "Закрыть установщик.",
            "Открыть TARVIS" => "Запустить установленное приложение и закрыть установщик.",
            "Другие действия" => "Вернуться к выбору действий с приложением.",
            "Установить снова" => "Вернуться к экрану установки TARVIS.",
            "Повторить" => "Повторить действие, которое не удалось завершить.",
            "Отменить загрузку" => "Остановить загрузку. Установка ещё не началась.",
            "Удалить" => "Удалить приложение и службу. Личные профили сохранятся.",
            "Восстановить" => "Восстановить файлы приложения и проверить службу.",
            _ => "Установить файлы из этого пакета. Личные профили сохранятся."
        });
        return button;
    }

    private void ClearActions()
    {
        AcceptButton = null; CancelButton = null;
        foreach (var panel in new[] { links, actions })
            foreach (Control child in panel.Controls.Cast<Control>().ToArray()) child.Dispose();
    }

    private Button AddClose(bool primary = false)
    {
        var close = MakeButton("Закрыть", primary: primary); close.Margin = Padding.Empty;
        close.Click += (_, _) => Close(); actions.Controls.Add(close); CancelButton = close;
        if (primary) { AcceptButton = close; close.Select(); }
        return close;
    }

    private void AddPrimary(string text, string symbol, Func<Task> action)
    {
        var button = MakeButton(text, symbol, primary: true); button.Margin = Padding.Empty;
        button.Click += async (_, _) => await action(); actions.Controls.Add(button); AcceptButton = button; button.Select();
    }

    private void AddBack(string text = "Другие действия")
    {
        var back = MakeButton(text, link: true); back.Click += (_, _) => ShowReady(); links.Controls.Add(back);
    }

    private void ShowReady()
    {
        completed = false; var version = Package.InstallationVersion;
        message.MinimumSize = Size.Empty;
        bool installed = version.Relation != SetupVersionRelation.Missing;
        bool same = version.Relation == SetupVersionRelation.Same;
        bool newer = version.Relation == SetupVersionRelation.Newer;
        bool repair = same && Package.CanRepair;
        string title = version.Relation switch
        {
            SetupVersionRelation.Older => "Обновление TARVIS",
            SetupVersionRelation.Same => repair ? "Восстановление TARVIS" : "Переустановка TARVIS",
            SetupVersionRelation.Newer => "Установлена более новая версия",
            _ => "Установка TARVIS"
        };
        SetStatus(title, newer ? "info" : installed ? "update" : "install", colors.Accent);
        message.Text = version.Relation switch
        {
            SetupVersionRelation.Older => $"Установленная версия: {version.InstalledVersion}. Новая версия: {Package.Version}.",
            SetupVersionRelation.Same => $"На компьютере установлена версия {version.InstalledVersion}. В этом пакете — та же версия.",
            SetupVersionRelation.Newer => $"На компьютере установлена версия {version.InstalledVersion}, в этом пакете — {Package.Version}. Установка более старой версии недоступна.",
            SetupVersionRelation.Unknown => "Версию установленной копии определить не удалось. Совместимость проверит установщик Windows.",
            _ => "Приложение и фоновая служба будут установлены на этот компьютер."
        };
        planText.Text = installed
            ? (repair ? "Файлы приложения и службы будут восстановлены." : "Файлы приложения и службы будут заменены.") + " Профили, SSH-доступ и ярлыки сохранятся. Активное подключение прервётся."
            : "Приложение и фоновая служба — в Program Files. Ярлыки — в меню «Пуск» и на рабочем столе.";
        browserText.Text = Package.OfflineWebView ? "WebView2 для входа ВК и CAPTCHA включён в установщик. При необходимости он установится без интернета." : "Для входа ВК и CAPTCHA нужен WebView2. При необходимости он загрузится с серверов Microsoft — понадобится интернет.";
        plan.Visible = !newer;
        progressBar.Visible = transfer.Visible = false;
        ClearActions();
        if (newer) AddPrimary("Открыть TARVIS", "open", () => { OpenApplication(); return Task.CompletedTask; });
        else AddPrimary(repair ? "Восстановить" : same ? "Переустановить" : installed && version.Relation == SetupVersionRelation.Older ? "Обновить" : "Установить",
            repair ? "repair" : installed ? "update" : "install", () => RunOperationAsync(repair ? "repair" : "install"));
        if (AcceptButton is Control primary)
            tips.SetToolTip(primary, newer ? "Открыть установленную более новую версию приложения." : repair ? "Восстановить файлы этой версии и проверить службу. Профили и SSH-доступ сохранятся." : "Установить файлы из этого пакета. Личные профили сохранятся.");
        var close = AddClose(); close.Margin = new Padding(0, 0, 8, 0);
        if (installed && !newer)
        {
            var open = MakeButton("Открыть TARVIS", "open", link: true); open.Click += (_, _) => OpenApplication(); links.Controls.Add(open);
        }
        if (installed)
        {
            var remove = MakeButton("Удалить", "remove");
            remove.Margin = close.Margin;
            tips.SetToolTip(remove, "Удалить приложение и службу с этого компьютера. Личные профили сохранятся.");
            remove.Click += async (_, _) => await RunOperationAsync("uninstall");
            // The action row flows from right to left. Keep keyboard navigation in visual order.
            actions.Controls.Add(remove); remove.TabIndex = 0; close.TabIndex = 1;
            if (AcceptButton is Control mainAction) mainAction.TabIndex = 2;
        }
        if (shown) FitState(); else MeasureText();
    }

    private void SetStatus(string title, string symbol, Color accent)
    {
        heading.Text = title; statusIcon.Symbol = symbol; statusIcon.ForeColor = accent; statusIcon.Invalidate();
        status.EdgeColor = accent; status.Invalidate();
    }

    private async Task RunOperationAsync(string operation, bool retry = false, SetupFilesBusy? closeWindows = null)
    {
        if (running) return;
        if (!retry && operation == "uninstall" && MessageBox.Show(this,
            "Приложение и фоновая служба будут удалены. Подключение TARVIS остановится.\n\nЛичные профили и SSH-доступ сохранятся на этом компьютере.",
            "Удалить TARVIS?", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        var previousVersion = Package.InstallationVersion;
        currentOperation = operation; completed = false; ResultCode = 1603;
        using var cancellation = new CancellationTokenSource(); activeDownload = cancellation; running = true;
        ClearActions(); plan.Visible = false;
        SetStatus(operation switch { "repair" => "Восстановление TARVIS", "uninstall" => "Удаление TARVIS", _ => previousVersion.Relation == SetupVersionRelation.Older ? "Обновление TARVIS" : previousVersion.Relation == SetupVersionRelation.Same ? "Переустановка TARVIS" : "Установка TARVIS" }, operation == "uninstall" ? "remove" : "install", colors.Accent);
        cancelDownload = MakeButton("Отменить загрузку"); cancelDownload.Visible = cancelDownload.Enabled = false;
        cancelDownload.Click += (_, _) => CancelDownload(); actions.Controls.Add(cancelDownload);
        message.MinimumSize = new Size(0, message.Font.Height * 2);
        ShowProgress(new("Подготавливаем установщик…"), fit: false);
        string resultMessage; string resultTitle; string resultIcon; Color resultColor; bool canOpen = false;
        SetupFilesBusy? busy = null;
        try
        {
            // Settle the compact layout before a native installer or UAC opens.
            await FitStateAsync();
            if (IsDisposed) return;
            IProgress<SetupProgress> progress = new Progress<SetupProgress>(value =>
            { if (running && ReferenceEquals(activeDownload, cancellation) && !cancellation.IsCancellationRequested) ShowProgress(value); });
            closeWindows?.RequestWindowClose(close: true);
            int result = await Package.RunAsync(operation, progress.Report, cancellation.Token);
            ResultCode = result;
            completed = result is 0 or 3010;
            resultTitle = result == 3010 ? "Нужна перезагрузка Windows" : operation switch
            { "uninstall" => "TARVIS удалён", "repair" => "TARVIS восстановлен", _ => previousVersion.Relation == SetupVersionRelation.Older ? "TARVIS обновлён" : previousVersion.Relation == SetupVersionRelation.Same ? "TARVIS переустановлен" : "TARVIS установлен" };
            resultMessage = result switch
            {
                3010 when operation == "uninstall" => "Для завершения удаления перезагрузите Windows. Личные профили и SSH-доступ сохранены.",
                3010 => "Изменения применены. Перезагрузите компьютер, прежде чем открывать TARVIS. Личные профили сохранены.",
                0 when operation == "uninstall" => "Приложение и служба удалены. Личные профили и SSH-доступ сохранены на этом компьютере.",
                0 => "Приложение и фоновая служба готовы к работе. Можно открыть TARVIS.",
                1602 => "Действие отменено. Его можно повторить, когда будете готовы.",
                _ => $"Установщик Windows не завершил действие. Код: {result}. Повторите попытку после устранения ошибки."
            };
            if (!completed) resultTitle = result == 1602 ? "Действие отменено" : "Не удалось завершить действие";
            resultIcon = result == 0 ? "check" : "info"; resultColor = result == 0 ? colors.Success : colors.Warning;
            canOpen = result == 0 && operation != "uninstall";
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223)
        { ResultCode = 1602; resultTitle = "Действие отменено"; resultMessage = "Запрос прав администратора отклонён. Для установки, восстановления или удаления подтвердите запрос Windows."; resultIcon = "info"; resultColor = colors.Warning; }
        catch (OperationCanceledException)
        { ResultCode = 1602; resultTitle = "Загрузка отменена"; resultMessage = "Установка TARVIS не началась. Её можно повторить позже."; resultIcon = "info"; resultColor = colors.Warning; }
        catch (SetupFilesBusy e)
        {
            busy = e;
            resultTitle = "Файлы TARVIS заняты"; resultMessage = e.Message;
            resultIcon = "info"; resultColor = colors.Warning;
        }
        catch (SetupFailure e)
        { ResultCode = e.ExitCode; completed = e.ExitCode == 3010; resultTitle = e.ExitCode == 3010 ? "Нужна перезагрузка Windows" : e.ExitCode == 1602 ? "Действие отменено" : "Не удалось завершить действие"; resultMessage = e.Message; resultIcon = "info"; resultColor = e.ExitCode is 1602 or 3010 ? colors.Warning : colors.Error; }
        catch
        { resultTitle = "Не удалось завершить действие"; resultMessage = "Проверьте свободное место, доступ к временной папке и права пользователя. Затем повторите попытку."; resultIcon = "info"; resultColor = colors.Error; }
        finally { running = false; activeDownload = null; cancelDownload = null; }

        ClearActions(); message.MinimumSize = Size.Empty;
        SetStatus(resultTitle, resultIcon, resultColor); message.Text = resultMessage;
        progressBar.Visible = transfer.Visible = false;
        if (canOpen) AddPrimary("Открыть TARVIS", "open", () => { OpenApplication(); return Task.CompletedTask; });
        else if (!completed) AddPrimary("Повторить", "update", () => RunOperationAsync(currentOperation, retry: true));
        var close = AddClose(primary: completed && !canOpen); if (canOpen || !completed) close.Margin = new Padding(0, 0, 8, 0);
        if (busy?.RequestWindowClose(close: false) is true)
        {
            var resolve = MakeButton("Закрыть окна и повторить", link: true);
            resolve.Click += async (_, _) => await RunOperationAsync(currentOperation, retry: true, closeWindows: busy);
            links.Controls.Add(resolve);
        }
        if (ResultCode != 3010)
            AddBack(operation == "uninstall" && completed && resultIcon == "check" ? "Установить снова" : "Другие действия");
        FitState();
    }

    private void CancelDownload()
    {
        if (cancelDownload?.Enabled != true) return;
        cancelDownload.Enabled = false; activeDownload?.Cancel(); message.Text = "Отменяем загрузку…";
        FitState(growOnly: true);
    }

    private void OpenApplication()
    {
        if (running) return;
        try
        {
            using var process = Process.Start(new ProcessStartInfo(Package.InstalledExe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(Package.InstalledExe)! });
            Close();
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223)
        { SetStatus("Запуск отменён", "info", colors.Warning); message.Text = "Нажмите «Открыть TARVIS», чтобы повторить запуск."; }
        catch
        { SetStatus("Не удалось открыть TARVIS", "info", colors.Error); message.Text = "Повторите запуск. Если приложение не открывается, вернитесь к другим действиям и выберите «Восстановить»."; }
        if (!IsDisposed) FitState();
    }

    private void ShowProgress(SetupProgress value, bool fit = true)
    {
        message.Text = value.Message; progressBar.Visible = transfer.Visible = true;
        if (value.Percentage is int percentage)
        {
            progressBar.Style = ProgressBarStyle.Continuous; progressBar.Value = percentage;
            transfer.Text = $"{value.Received / 1048576.0:F1} из {value.Total!.Value / 1048576.0:F1} МБ · {percentage}%";
        }
        else { progressBar.Style = ProgressBarStyle.Marquee; transfer.Text = "Дождитесь завершения этого шага."; }
        if (cancelDownload != null) cancelDownload.Visible = cancelDownload.Enabled = value.CanCancel;
        CancelButton = value.CanCancel ? cancelDownload : null;
        MeasureText();
        if (fit) FitState(growOnly: true);
    }

    private void MeasureText()
    {
        if (measuring || IsDisposed) return;
        measuring = true;
        foreach (var layout in measureLayouts) layout.SuspendLayout();
        try
        {
            measuredViewportWidth = viewport.Width;
            status.Margin = new Padding(0, 0, 0, plan.Visible ? LogicalToDeviceUnits(14) : 0);
            // Reserve the scrollbar gutter even while a transition clips the
            // content, so text never reflows as the scrollbar appears/disappears.
            int width = Math.Max(1, measuredViewportWidth - viewport.Padding.Horizontal - SystemInformation.VerticalScrollBarWidth);
            int inner = Math.Max(1, width - status.Padding.Horizontal - statusIcon.Width - statusIcon.Margin.Right);
            foreach (var label in new[] { heading, message, transfer }) label.MaximumSize = new Size(inner, 0);
            foreach (var label in new[] { planText, browserText }) label.MaximumSize = new Size(Math.Max(1, width - plan.Padding.Horizontal), 0);
            // DockStyle.Top owns the content width. Assigning a narrower width
            // here fights docking and repeatedly lays out every nested table.
            int buttonWidth = links.GetPreferredSize(Size.Empty).Width + actions.GetPreferredSize(Size.Empty).Width + LogicalToDeviceUnits(16);
            int inset = LogicalToDeviceUnits(28);
            if (links.Controls.Count > 0 && actions.Controls.Count == 3)
                inset = Math.Clamp((ClientSize.Width - buttonWidth) / 2, LogicalToDeviceUnits(6), inset);
            if (footer.Padding.Left != inset)
                footer.Padding = new Padding(inset, footer.Padding.Top, inset, footer.Padding.Bottom);
            bool stack = buttonWidth + footer.Padding.Horizontal > ClientSize.Width;
            if (stack != stackedFooter)
            {
                stackedFooter = stack; footer.SuspendLayout();
                footer.SetColumnSpan(links, stack ? 2 : 1);
                footer.SetCellPosition(actions, new TableLayoutPanelCellPosition(1, stack ? 1 : 0));
                footer.RowCount = stack ? 2 : 1;
                footer.RowStyles.Clear();
                for (int row = 0; row < footer.RowCount; row++) footer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                links.Margin = new Padding(0, 0, 0, stack ? 8 * DeviceDpi / 96 : 0);
                footer.ResumeLayout(true);
            }
        }
        finally
        {
            // Apply changed constraints together, from children to parents.
            for (int i = measureLayouts.Length - 1; i >= 0; i--) measureLayouts[i].ResumeLayout(true);
            measuring = false;
        }
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    { StopSizeTransition(); base.OnDpiChanged(e); FitState(animate: false); }

    protected override void OnResize(EventArgs e)
    {
        if (WindowState != FormWindowState.Normal)
        {
            StopSizeTransition();
        }
        base.OnResize(e);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int dark = !SystemInformation.HighContrast && colors.Surface.GetBrightness() < .5f ? 1 : 0;
        if (DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int)) != 0)
            _ = DwmSetWindowAttribute(Handle, 19, ref dark, sizeof(int));
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    private void FitState(bool animate = true, bool growOnly = false) => _ = FitStateAsync(animate, growOnly);

    private Task FitStateAsync(bool animate = true, bool growOnly = false)
    {
        if (!shown || IsDisposed || Disposing || sizingByUser) return Task.CompletedTask;
        MeasureText(); PerformLayout();
        var work = Screen.FromControl(this).WorkingArea;
        int frame = Height - ClientSize.Height;
        // Keep the header, actions and a usable scrolling viewport visible.
        // The remaining height is determined by the current content, not a
        // screen-resolution preset or the size of the initial page.
        MinimumSize = new Size(Math.Min(work.Width, 620 * DeviceDpi / 96),
            Math.Min(work.Height, header.Height + footer.Height + viewport.Padding.Vertical + Font.Height * 3 + frame));
        if (WindowState != FormWindowState.Normal) return Task.CompletedTask;
        int preferred = header.Height + footer.Height + viewport.Padding.Vertical +
            content.GetPreferredSize(new Size(content.Width, 0)).Height + frame;
        if (growOnly) preferred = Math.Max(preferred, sizeCompletion != null ? sizeTarget.Height : Height);
        var target = SetupWindowSizing.Fit(Bounds, work, preferred, MinimumSize);
        if (sizeCompletion != null && target == sizeTarget) return sizeCompletion.Task;
        StopSizeTransition();
        viewport.AutoScrollPosition = Point.Empty;
        if (target == Bounds) return Task.CompletedTask;
        if (!animate || !ContainsFocus || !AnimationsEnabled())
        {
            Bounds = target;
            return Task.CompletedTask;
        }
        sizeFrom = Bounds; sizeTarget = target; previousFrame = 0;
        sizeCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        viewport.AutoScroll = false;
        sizeClock.Restart(); sizeTimer.Start();
        return sizeCompletion.Task;
    }

    private static bool AnimationsEnabled() => !SystemInformation.TerminalServerSession && !SystemInformation.HighContrast &&
        SystemParametersInfo(0x1042 /* SPI_GETCLIENTAREAANIMATION */, 0, out int enabled, 0) && enabled != 0;

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action, uint parameter, out int value, uint flags);

    private void AnimateSize()
    {
        double elapsed = sizeClock.Elapsed.TotalMilliseconds;
        if (elapsed >= SetupWindowSizing.TransitionMilliseconds || elapsed - previousFrame > 50)
        { StopSizeTransition(finish: true); return; }
        previousFrame = elapsed;
        Bounds = SetupWindowSizing.Frame(sizeFrom, sizeTarget, elapsed);
    }

    private void StopSizeTransition(bool finish = false)
    {
        if (sizeCompletion == null) return;
        var completion = sizeCompletion; sizeCompletion = null;
        sizeTimer.Stop(); sizeClock.Stop();
        if (finish && !IsDisposed && WindowState == FormWindowState.Normal) Bounds = sizeTarget;
        viewport.AutoScroll = true;
        completion.TrySetResult(true);
    }

    protected override void Dispose(bool disposing)
    { if (disposing) { StopSizeTransition(); sizeTimer.Dispose(); tips.Dispose(); } base.Dispose(disposing); }
}
