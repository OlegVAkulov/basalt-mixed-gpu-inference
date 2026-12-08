using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using QwenLauncher.Core;

namespace QwenLauncher;

public partial class MainWindow : Window
{
    readonly QwenController _controller;
    readonly bool _smoke;

    /// <summary>Путь к отчёту для режима --smoke (проверка без показа окна).</summary>
    public string? SmokeReportPath { get; set; }

    UpdateCheckWindow? _updateWindow;
    CancellationTokenSource? _updateCts;
    LauncherUpdateRuntime? _updateRuntime;

    public MainWindow() : this(false)
    {
    }

    public MainWindow(bool smoke)
    {
        _smoke = smoke;
        App.Trace("window-ctor-begin");
        InitializeComponent();
        App.Trace("window-xaml-loaded");

        _controller = QwenController.FromConfig();
        App.Trace($"window-config-loaded phase={_controller.Current.Phase}");
        _controller.StateChanged += OnControllerStateChanged;

        HarnessAddressText.Text = _controller.AddressText;
        ModelAliasText.Text = _controller.ModelAlias;
        ModelAliasText.ToolTip = _controller.ModelAlias;

        ApplyState(_controller.Current);

        SourceInitialized += (_, _) => TryEnableDarkTitleBar();
        Loaded += OnLoadedAsync;
        // Закрытие окна не отправляет выгрузку и не трогает процессы:
        // состояние модели остаётся неизменным.
        Closed += (_, _) =>
        {
            _updateCts?.Cancel();
            _updateRuntime?.Dispose();
            _controller.Dispose();
        };

        if (_smoke)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -32000;
            Top = -32000;
            ShowInTaskbar = false;
        }
    }

    async void OnLoadedAsync(object sender, RoutedEventArgs e)
    {
        App.Trace("window-loaded-event");
        _controller.StartAutoRefresh();

        // Автообновление: локальное хранилище, восстановление прерванных операций
        // после перезапуска и возобновление фонового цикла, если режим был включён.
        if (_controller.Profile is not null)
        {
            _updateRuntime = new LauncherUpdateRuntime(_controller);
            _ = RecoverAndResumeAsync();
        }

        if (_smoke) await RunSmokeAsync();
    }

    async Task RecoverAndResumeAsync()
    {
        var runtime = _updateRuntime;
        if (runtime is null) return;
        try
        {
            await runtime.RecoverAsync();
            if (!string.IsNullOrEmpty(runtime.RecoveryNote))
            {
                RecoveryText.Text = runtime.RecoveryNote;
                RecoveryText.Visibility = Visibility.Visible;
                App.Trace($"recovery-note: {runtime.RecoveryNote}");
            }
            runtime.ResumeIfEnabled();
        }
        catch (Exception ex)
        {
            App.Trace($"recovery-error: {ex.Message}");
        }
    }

    // ------------------------------------------------------------------ состояние UI

    void OnControllerStateChanged(UiState state)
    {
        if (Dispatcher.CheckAccess()) ApplyState(state);
        else Dispatcher.BeginInvoke(new Action(() => ApplyState(state)), DispatcherPriority.Background);
    }

    void ApplyState(UiState state)
    {
        HeadlineText.Text = state.Headline;

        if (!string.IsNullOrEmpty(state.Detail))
        {
            DetailText.Text = state.Detail;
            DetailText.Visibility = Visibility.Visible;
        }
        else
        {
            DetailText.Visibility = Visibility.Collapsed;
        }

        if (!string.IsNullOrEmpty(state.ErrorReason))
        {
            ErrorText.Text = state.ErrorReason;
            ErrorText.Visibility = Visibility.Visible;
        }
        else
        {
            ErrorText.Visibility = Visibility.Collapsed;
        }

        StateDot.Fill = DotBrushFor(state.Phase);

        if (state.Phase == LauncherPhase.LoadingModel)
        {
            ProgressPanel.Visibility = Visibility.Visible;
            if (state.HasPercent)
            {
                // Фактический percent сервера, включая 0%: цифра и заполнение полосы.
                ShowDeterminateProgress(Math.Clamp(state.ProgressPercent!.Value, 0, 100));
            }
            else
            {
                // Сервер процент пока не отдаёт — заметный индикатор неопределённого прогресса.
                ShowIndeterminateProgress();
            }
        }
        else
        {
            ProgressPanel.Visibility = Visibility.Collapsed;
            StopIndeterminateProgress();
        }

        // Повторные клики исключены: кнопки блокируются на время операции.
        var canAct = !state.IsBusy && state.Phase != LauncherPhase.ConfigError;
        StartButton.IsEnabled = canAct;
        StopButton.IsEnabled = canAct;

        FooterText.Text = state.LastChecked is { } checkedAt
            ? $"Проверено: {checkedAt.LocalDateTime:HH:mm:ss}"
            : "Статус ещё не проверялся";
    }

    void ShowDeterminateProgress(double percent)
    {
        StopIndeterminateProgress();
        IndeterminateTrack.Visibility = Visibility.Collapsed;
        LoadProgress.Visibility = Visibility.Visible;
        LoadProgress.Value = percent;
        ProgressText.Text = $"Идёт загрузка: {percent:F0}%";
    }

    void ShowIndeterminateProgress()
    {
        LoadProgress.Visibility = Visibility.Collapsed;
        IndeterminateTrack.Visibility = Visibility.Visible;
        ProgressText.Text = "Идёт загрузка… точный процент сервер пока не сообщает";
        StartIndeterminateProgress();
    }

    // ------------------------------------------------- индикатор неопределённого прогресса

    bool _marqueeStarted;

    void StartIndeterminateProgress()
    {
        if (_marqueeStarted) return;
        _marqueeStarted = true;
        IndeterminateTrack.SizeChanged += OnMarqueeTrackSizeChanged;
        UpdateMarquee();
    }

    void StopIndeterminateProgress()
    {
        if (!_marqueeStarted) return;
        _marqueeStarted = false;
        IndeterminateTrack.SizeChanged -= OnMarqueeTrackSizeChanged;
        IndeterminateTranslate.BeginAnimation(TranslateTransform.XProperty, null);
    }

    void OnMarqueeTrackSizeChanged(object sender, SizeChangedEventArgs e) => UpdateMarquee();

    void UpdateMarquee()
    {
        double track = IndeterminateTrack.ActualWidth;
        double blob = IndeterminateBlob.ActualWidth;
        if (track <= 0) return;

        // Движок от -ширины блока до правого края полосы; скорость ~140 px/с.
        double distance = track + blob;
        var animation = new DoubleAnimation(-blob - 2, track, TimeSpan.FromSeconds(Math.Max(0.6, distance / 140.0)))
        {
            RepeatBehavior = RepeatBehavior.Forever,
        };
        IndeterminateTranslate.BeginAnimation(TranslateTransform.XProperty, animation);
    }

    Brush DotBrushFor(LauncherPhase phase) => phase switch
    {
        LauncherPhase.Ready => (Brush)FindResource("SuccessBrush"),
        LauncherPhase.ServerDown => (Brush)FindResource("WarningBrush"),
        LauncherPhase.OperationFailed or LauncherPhase.ConfigError => (Brush)FindResource("ErrorBrush"),
        LauncherPhase.LoadingModel or LauncherPhase.StartingServer
            or LauncherPhase.WaitingForServer or LauncherPhase.UnloadingModel => (Brush)FindResource("AccentBrush"),
        _ => (Brush)FindResource("MutedBrush"),
    };

    // ------------------------------------------------------------------ кнопки

    async void OnStartClick(object sender, RoutedEventArgs e)
    {
        StartButton.IsEnabled = false;
        StopButton.IsEnabled = false;
        await _controller.StartAsync();
    }

    async void OnStopClick(object sender, RoutedEventArgs e)
    {
        // Дополнительное подтверждение: защита от случайной остановки рабочей
        // модели. Диалог показывается только когда останавливать есть что
        // (модель загружена или идёт загрузка/выгрузка); отмена — действие по
        // умолчанию, подтверждение требует явного нажатия.
        var state = _controller.Current;
        if (StopConfirmationPolicy.RequiresConfirmation(state.Phase, _controller.LastSnapshot))
        {
            var dialog = new StopConfirmationWindow
            {
                Owner = this,
                Details = $"Модель будет выгружена из памяти: текущие запросы Harness ({_controller.AddressText}) прервутся. " +
                          "Сервер Basalt и настроенный адрес продолжат работать.",
            };
            if (dialog.ShowDialog() != true) return;
        }

        StartButton.IsEnabled = false;
        StopButton.IsEnabled = false;
        await _controller.StopAsync();
    }

    // ------------------------------------------------------------------ проверка обновлений

    async void OnUpdateCheckClick(object sender, RoutedEventArgs e)
    {
        // Окно отчёта немодальное: проверка не блокирует главное окно.
        if (_updateWindow is { IsLoaded: true })
        {
            _updateWindow.Activate();
            return;
        }

        _updateCts?.Cancel();
        _updateCts = new CancellationTokenSource();
        var ct = _updateCts.Token;

        UpdateCheckButton.IsEnabled = false;
        var checker = new UpdateChecker(_controller.Profile, activeVersion: _updateRuntime?.ActiveVersion);
        _updateWindow = new UpdateCheckWindow { Owner = this };
        if (_updateRuntime is not null) _updateWindow.AttachRuntime(_updateRuntime);
        _updateWindow.Closed += (_, _) =>
        {
            UpdateCheckButton.IsEnabled = true;
            _updateWindow = null;
        };
        _updateWindow.Show();

        try
        {
            var report = await checker.CheckAllAsync(ct, item => _updateWindow.ReportItem(item));
            _updateWindow.ReportComplete(report);
        }
        catch (OperationCanceledException)
        {
            _updateWindow.ReportCancelled();
        }
        finally
        {
            _updateCts?.Dispose();
            _updateCts = null;
        }
    }

    // ------------------------------------------------------------------ тёмная рамка окна

    [DllImport("dwmapi.dll", SetLastError = true)]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int pvAttribute, int cbAttribute);

    void TryEnableDarkTitleBar()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            int useDark = 1;
            // DWMWA_USE_IMMERSIVE_DARK_MODE: 20 на актуальных сборках Windows 10/11, 19 на ранних.
            if (DwmSetWindowAttribute(hwnd, 20, ref useDark, 4) != 0)
                DwmSetWindowAttribute(hwnd, 19, ref useDark, 4);
        }
        catch
        {
            // Необязательный визуальный эффект — молча пропускаем.
        }
    }

    // ------------------------------------------------------------------ режим --smoke

    async Task RunSmokeAsync()
    {
        App.Trace("smoke-begin");
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (_controller.Current.Phase == LauncherPhase.Initializing && DateTime.UtcNow < deadline)
            await Task.Delay(100);

        App.Trace($"smoke-initial-phase={_controller.Current.Phase}");
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        await Task.Delay(300); // кадровый проход после первичной проверки

        var state = _controller.Current;
        var sb = new StringBuilder();

        // Эмпирическая проверка полосы прогресса: синтетическое состояние загрузки
        // с percent=78 — PART_Indicator обязан получить ~78% ширины PART_Track.
        ApplyState(new UiState(LauncherPhase.LoadingModel, "Проверка полосы", null, null, 78, true, DateTimeOffset.Now));
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        await Task.Delay(250);
        var trackEl = LoadProgress.Template?.FindName("PART_Track", LoadProgress) as FrameworkElement;
        var indicatorEl = LoadProgress.Template?.FindName("PART_Indicator", LoadProgress) as FrameworkElement;
        var trackWidth = trackEl?.ActualWidth ?? -1;
        var indicatorWidth = indicatorEl?.ActualWidth ?? -1;

        // Неопределённый прогресс: percent=null — показывается движущийся индикатор.
        ApplyState(new UiState(LauncherPhase.LoadingModel, "Проверка индикатора", null, null, null, true, DateTimeOffset.Now));
        await Task.Delay(250);
        var indeterminateVisible = IndeterminateTrack.Visibility == Visibility.Visible;
        var marqueeRunning = _marqueeStarted;

        // Возврат к реальному состоянию контроллера.
        ApplyState(_controller.Current);

        sb.AppendLine("smoke=ok");
        sb.AppendLine("window_created=true");
        sb.AppendLine($"window_size={ActualWidth}x{ActualHeight}");
        sb.AppendLine($"phase={state.Phase}");
        sb.AppendLine($"headline={state.Headline}");
        sb.AppendLine($"detail={state.Detail}");
        sb.AppendLine($"error={state.ErrorReason}");
        sb.AppendLine($"address={HarnessAddressText.Text}");
        sb.AppendLine($"alias={ModelAliasText.Text}");
        sb.AppendLine($"start_enabled={StartButton.IsEnabled}");
        sb.AppendLine($"stop_enabled={StopButton.IsEnabled}");
        sb.AppendLine($"update_button={UpdateCheckButton.IsEnabled}");
        // Даём рантайму автообновления завершить восстановление прерванных операций.
        await Task.Delay(300);
        sb.AppendLine($"update_runtime_ready={_updateRuntime is not null}");
        sb.AppendLine($"auto_update_enabled={_updateRuntime?.AutoEnabled.ToString().ToLowerInvariant() ?? "false"}");
        sb.AppendLine($"recovery_note={_updateRuntime?.RecoveryNote ?? "-"}");
        sb.AppendLine($"active_version={_updateRuntime?.ActiveVersion?.Version ?? "-"}");

        // Конструирование окна обновлений за пределами экрана: новая панель
        // автообновления (переключатель, откат, версия из манифеста) обязана создаваться.
        try
        {
            var uw = new UpdateCheckWindow
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -32000,
                Top = -32000,
                ShowInTaskbar = false,
            };
            if (_updateRuntime is not null) uw.AttachRuntime(_updateRuntime);
            uw.Show();
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            await Task.Delay(200);
            sb.AppendLine($"update_window_built=true");
            sb.AppendLine($"auto_toggle_present={uw.AutoTogglePresent.ToString().ToLowerInvariant()}");
            sb.AppendLine($"rollback_button_present={uw.RollbackButtonPresent.ToString().ToLowerInvariant()}");
            sb.AppendLine($"update_basalt_button_present={uw.UpdateBasaltButtonPresent.ToString().ToLowerInvariant()}");
            sb.AppendLine($"copy_link_button_present={uw.CopyLinkButtonPresent.ToString().ToLowerInvariant()}");
            sb.AppendLine($"update_window_version_info={uw.AutoVersionInfo}");

            // Рендер версии и причины отказа рядом с кнопкой «Обновить Basalt»:
            // синтетический статус отказа подаётся в тот же обработчик, что и боевой.
            uw.ShowAutoStatus(new AutoUpdateStatus
            {
                Stage = AutoUpdateStage.Failed,
                Headline = "Basalt не обновлён",
                BlockingStage = "build_timeout",
                Error = "smoke: тестовая причина отказа",
            });
            sb.AppendLine($"update_hint_text_renders={(!string.IsNullOrWhiteSpace(uw.UpdateBasaltHintTextForSmoke)).ToString().ToLowerInvariant()}");
            sb.AppendLine($"update_hint_text={uw.UpdateBasaltHintTextForSmoke}");
            sb.AppendLine($"auto_status_text={uw.AutoStatusTextForSmoke}");

            // Кнопка «Скопировать ссылку» видна у каждой карточки со ссылкой постоянно.
            uw.ReportItem(new UpdateItem("Basalt", UpdateItemState.Ok, "fixture", null, null,
                "https://example.com/fixture", "fixture link"));
            sb.AppendLine($"copy_link_visible_with_link={uw.CopyLinkVisibleWithLink.ToString().ToLowerInvariant()}");
            uw.Close();

            // Диалог подтверждения остановки конструируется без показа (проверка XAML).
            var confirm = new StopConfirmationWindow();
            confirm.Details = "проверка конструкции";
            sb.AppendLine($"stop_confirmation_window_builds=true");
            confirm.Close();
        }
        catch (Exception ex)
        {
            sb.AppendLine($"update_window_built=false ({ex.Message})");
        }
        sb.AppendLine($"window_icon_loaded={Icon is not null}");
        sb.AppendLine($"exe_path={Environment.ProcessPath}");
        sb.AppendLine($"progress_track_width={trackWidth:F1}");
        sb.AppendLine($"progress_indicator_width={indicatorWidth:F1}");
        sb.AppendLine($"progress_filled_78={indicatorWidth > trackWidth * 0.6 && indicatorWidth < trackWidth}");
        sb.AppendLine($"indeterminate_visible={indeterminateVisible}");
        sb.AppendLine($"marquee_running={marqueeRunning}");

        var text = sb.ToString();
        try
        {
            Console.Out.Write(text);
            Console.Out.Flush();
        }
        catch
        {
            // без консоли — пишем только в файл
        }

        if (!string.IsNullOrEmpty(SmokeReportPath))
        {
            try { File.WriteAllText(SmokeReportPath!, text, Encoding.UTF8); }
            catch { /* отчёт не критичен для основного сценария */ }
        }

        App.Trace("smoke-shutdown");
        Application.Current.Shutdown();
    }
}