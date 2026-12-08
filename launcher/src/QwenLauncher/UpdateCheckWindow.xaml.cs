using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using QwenLauncher.Core;

namespace QwenLauncher;

/// <summary>
/// Отчёт команды «Проверить обновления»: три независимые карточки, каждая
/// заполняется сразу по готовности своего источника. Окно немодальное.
/// </summary>
public partial class UpdateCheckWindow : Window
{
    readonly Dictionary<string, CardParts> _cards = new(StringComparer.Ordinal);
    LauncherUpdateRuntime? _runtime;
    CancellationTokenSource? _manualOpCts;
    bool _toggleSyncing;

    /// <summary>Открытие ссылок в браузере по умолчанию и копирование адреса.</summary>
    readonly UpdateLinkHandler _linkHandler = new(clipboardSetter: text => Clipboard.SetText(text));

    sealed class CardParts
    {
        public required Ellipse Dot { get; init; }
        public required TextBlock StateText { get; init; }
        public required TextBlock Headline { get; init; }
        public required TextBlock Detail { get; init; }
        public required Button Link { get; init; }
        public required Button CopyLink { get; init; }
    }

    static readonly (string Title, string Pending)[] InitialItems =
    [
        ("Basalt", "Проверка: локальная сборка и последний стабильный релиз GitHub…"),
        ("NVFP4-пак", "Проверка: SHA-256 файла пака на Hugging Face…"),
        ("Исходная модель", "Проверка: ревизии и метаданные весов Qwen/Qwen4-35B-A3B…"),
    ];

    public UpdateCheckWindow()
    {
        InitializeComponent();
        foreach (var (title, pending) in InitialItems)
            _cards[title] = AddCard(title, pending);
        Closed += (_, _) =>
        {
            _manualOpCts?.Cancel();
            _manualOpCts?.Dispose();
            _manualOpCts = null;
        };
    }

    // ------------------------------------------------------------------ автообновление

    /// <summary>Подключает рантайм автообновления (вызывается главным окном до Show).</summary>
    public void AttachRuntime(LauncherUpdateRuntime runtime)
    {
        _runtime = runtime;
        runtime.Updater.StatusChanged += OnAutoStatusChanged;
        _toggleSyncing = true;
        AutoUpdateToggle.IsChecked = runtime.AutoEnabled;
        _toggleSyncing = false;
        RefreshActiveVersionText();
        ShowAutoStatus(runtime.Updater.Current);
        if (!string.IsNullOrEmpty(runtime.RecoveryNote))
        {
            AutoDetailText.Text = runtime.RecoveryNote;
            AutoStatusText.Foreground = (Brush)FindResource("WarningBrush");
        }
        else
        {
            AutoStatusText.Text = runtime.AutoEnabled
                ? "Автообновление включено: фоновая проверка запущена."
                : "Автообновление выключено (по умолчанию).";
            AutoStatusText.Foreground = (Brush)FindResource("TextBrush");
        }
    }

    void OnAutoToggleChanged(object sender, RoutedEventArgs e)
    {
        if (_toggleSyncing || _runtime is null) return;
        var enabled = AutoUpdateToggle.IsChecked == true;
        _runtime.SetAutoEnabled(enabled);
        AutoStatusText.Text = enabled
            ? "Автообновление включено: фоновая проверка запущена."
            : "Автообновление выключено.";
        AutoStatusText.Foreground = (Brush)FindResource("TextBrush");
        AutoDetailText.Text = null;
        UpdateAutoButtons(enabled);
    }

    /// <summary>
    /// Кнопка «Обновить Basalt»: разовый запуск полного цикла — проверка последнего
    /// стабильного релиза, подготовка проверенного кандидата и применение. Рабочая
    /// версия меняется только при новом проверенном релизе, выгруженной модели и
    /// подтверждённом простое; при совпадении активной базы с релизом — «Basalt актуален».
    /// </summary>
    async void OnUpdateBasaltClick(object sender, RoutedEventArgs e)
    {
        if (_runtime is null || _manualOpCts is not null) return;
        if (_runtime.Updater.IsRunning)
        {
            UpdateBasaltHintText.Text = "Обновление уже выполняется: дождитесь завершения текущей операции или отмените её.";
            UpdateBasaltHintText.Foreground = (Brush)FindResource("WarningBrush");
            UpdateBasaltHintText.Visibility = Visibility.Visible;
            return;
        }

        _manualOpCts = new CancellationTokenSource();
        UpdateBasaltButton.IsEnabled = false;
        RollbackButton.IsEnabled = false;
        RetryReleaseButton.IsEnabled = false;
        UpdateBasaltHintText.Text = "Выполняется разовый цикл: проверка релиза, подготовка кандидата, применение при простое…";
        UpdateBasaltHintText.Foreground = (Brush)FindResource("MutedBrush");
        UpdateBasaltHintText.Visibility = Visibility.Visible;
        try
        {
            // Промежуточные и итоговые статусы приходят через событие StatusChanged
            // (ShowAutoStatus): ожидание простоя, блокирующие причины и итог.
            var status = await _runtime.Updater.RunPassAsync(_manualOpCts.Token);
            // Итог разовой команды — рядом с кнопкой (конкретная причина или «Basalt актуален»).
            var hint = string.Join(" ", new[] { status.Headline, status.BlockingStage, status.Error }
                .Where(s => !string.IsNullOrEmpty(s)));
            if (!string.IsNullOrEmpty(hint))
            {
                UpdateBasaltHintText.Text = hint;
                UpdateBasaltHintText.Foreground = status.Stage is AutoUpdateStage.Failed or AutoUpdateStage.RolledBack
                    ? (Brush)FindResource("ErrorBrush")
                    : (Brush)FindResource("MutedBrush");
                UpdateBasaltHintText.Visibility = Visibility.Visible;
            }
        }
        catch (OperationCanceledException)
        {
            UpdateBasaltHintText.Text = "Команда «Обновить Basalt» отменена; активная версия не изменилась.";
            UpdateBasaltHintText.Foreground = (Brush)FindResource("WarningBrush");
            UpdateBasaltHintText.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            UpdateBasaltHintText.Text = $"Команда не выполнена: {ex.Message}";
            UpdateBasaltHintText.Foreground = (Brush)FindResource("ErrorBrush");
            UpdateBasaltHintText.Visibility = Visibility.Visible;
        }
        finally
        {
            _manualOpCts?.Dispose();
            _manualOpCts = null;
            UpdateAutoButtons(_runtime?.AutoEnabled == true);
        }
    }

    void OnAutoStatusChanged(AutoUpdateStatus status)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => OnAutoStatusChanged(status)), DispatcherPriority.Background);
            return;
        }
        ShowAutoStatus(status);
        RefreshActiveVersionText();
    }

    internal void ShowAutoStatus(AutoUpdateStatus status)
    {
        if (AutoStatusText is null) return; // окно ещё создаётся

        AutoStatusText.Text = status.Headline;
        AutoDetailText.Text = string.Join(" ", new[] { status.Detail, status.Error }
            .Where(s => !string.IsNullOrEmpty(s)));

        Brush statusBrush = status.Stage switch
        {
            AutoUpdateStage.Completed => (Brush)FindResource("SuccessBrush"),
            AutoUpdateStage.Failed or AutoUpdateStage.RolledBack => (Brush)FindResource("ErrorBrush"),
            AutoUpdateStage.WaitingForIdle => (Brush)FindResource("WarningBrush"),
            _ => (Brush)FindResource("TextBrush"),
        };
        // «Basalt актуален» — положительный итог разовой команды.
        if (status.Stage == AutoUpdateStage.Skipped &&
            status.Headline.Contains("актуален", StringComparison.OrdinalIgnoreCase))
            statusBrush = (Brush)FindResource("SuccessBrush");
        AutoStatusText.Foreground = statusBrush;

        if (!string.IsNullOrEmpty(status.WaitingReason))
        {
            AutoWaitingText.Text = $"Ожидание: {status.WaitingReason}. Этап возобновится в простое.";
            AutoWaitingText.Visibility = Visibility.Visible;
        }
        else
        {
            AutoWaitingText.Visibility = Visibility.Collapsed;
        }

        // Конкретная причина рядом с кнопкой «Обновить Basalt»: итог последней команды.
        // Итоговый статус приходит с IsRunning=true (он устанавливается до выхода
        // из RunPassAsync), поэтому признак IsRunning здесь не используется.
        if (UpdateBasaltHintText is not null &&
            status.Stage is AutoUpdateStage.Completed or AutoUpdateStage.Failed
                or AutoUpdateStage.RolledBack or AutoUpdateStage.Skipped or AutoUpdateStage.Cancelled)
        {
            var hint = string.Join(" ", new[] { status.Headline, status.BlockingStage, status.Error }
                .Where(s => !string.IsNullOrEmpty(s)));
            if (!string.IsNullOrEmpty(hint))
            {
                UpdateBasaltHintText.Text = hint;
                UpdateBasaltHintText.Foreground = status.Stage is AutoUpdateStage.Failed or AutoUpdateStage.RolledBack
                    ? (Brush)FindResource("ErrorBrush")
                    : (Brush)FindResource("MutedBrush");
                UpdateBasaltHintText.Visibility = Visibility.Visible;
            }
        }

        CancelAutoButton.Visibility = status.IsRunning ? Visibility.Visible : Visibility.Collapsed;
        UpdateAutoButtons(_runtime?.AutoEnabled == true);
    }

    void UpdateAutoButtons(bool autoEnabled)
    {
        var running = _runtime?.Updater.IsRunning == true;
        UpdateBasaltButton.IsEnabled = !running && _manualOpCts is null;
        RollbackButton.IsEnabled = !running;
        RetryReleaseButton.IsEnabled = !running;
        AutoUpdateToggle.IsEnabled = !running || _runtime?.Updater.Current.Stage is AutoUpdateStage.WaitingForIdle;
    }

    void RefreshActiveVersionText()
    {
        if (ActiveVersionText is null) return;
        var record = _runtime?.ActiveVersion;
        ActiveVersionText.Text = record is null
            ? "Активная версия Basalt не определена: манифест отсутствует."
            : DescribeActiveVersion(record);
    }

    internal static string DescribeActiveVersion(ActiveVersionRecord record)
    {
        var parts = new List<string> { $"Активная версия: Basalt {record.Version}" };
        if (!string.IsNullOrEmpty(record.BuildRevision))
            parts.Add($"сборка {record.BuildRevision[..Math.Min(12, record.BuildRevision.Length)]}");
        if (!string.IsNullOrEmpty(record.BinarySha256))
            parts.Add($"бинарник SHA-256 {record.BinarySha256[..Math.Min(12, record.BinarySha256.Length)]}");
        if (!string.IsNullOrEmpty(record.WeightsSha256))
            parts.Add($"веса SHA-256 {record.WeightsSha256[..Math.Min(12, record.WeightsSha256.Length)]}");
        parts.Add(record.VerificationId is null
            ? "подтверждение совместимости не выполнялось"
            : $"подтверждение {record.VerificationId[..Math.Min(12, record.VerificationId.Length)]}");
        return string.Join(" · ", parts);
    }

    async void OnRollbackClick(object sender, RoutedEventArgs e)
    {
        if (_runtime is null || _manualOpCts is not null) return;
        _manualOpCts = new CancellationTokenSource();
        RollbackButton.IsEnabled = false;
        RetryReleaseButton.IsEnabled = false;
        UpdateBasaltButton.IsEnabled = false;
        try
        {
            AutoDetailText.Text = "Выполняется откат предыдущей версии…";
            var status = await _runtime.Updater.RollbackAsync(_manualOpCts.Token);
            AutoStatusText.Text = status.Headline;
            AutoStatusText.Foreground = status.Stage == AutoUpdateStage.Completed
                ? (Brush)FindResource("SuccessBrush")
                : (Brush)FindResource("ErrorBrush");
            AutoDetailText.Text = string.Join(" ", new[] { status.Detail, status.Error }
                .Where(s => !string.IsNullOrEmpty(s)));
            _runtime.RefreshActiveVersion();
            RefreshActiveVersionText();
        }
        catch (OperationCanceledException)
        {
            AutoDetailText.Text = "Откат отменён.";
        }
        catch (Exception ex)
        {
            AutoStatusText.Text = "Откат не выполнен";
            AutoStatusText.Foreground = (Brush)FindResource("ErrorBrush");
            AutoDetailText.Text = ex.Message;
        }
        finally
        {
            _manualOpCts?.Dispose();
            _manualOpCts = null;
            UpdateAutoButtons(_runtime?.AutoEnabled == true);
        }
    }

    async void OnRetryReleaseClick(object sender, RoutedEventArgs e)
    {
        if (_runtime is null || _manualOpCts is not null) return;
        _manualOpCts = new CancellationTokenSource();
        UpdateAutoButtons(true);
        UpdateBasaltButton.IsEnabled = false;
        try
        {
            AutoDetailText.Text = "Явный повтор: обработка последнего релиза выполняется…";
            await _runtime.Updater.RunPassExplicitRetryAsync(_manualOpCts.Token);
        }
        catch (OperationCanceledException)
        {
            AutoDetailText.Text = "Повтор отменён.";
        }
        catch (Exception ex)
        {
            AutoDetailText.Text = $"Повтор не выполнен: {ex.Message}";
        }
        finally
        {
            _manualOpCts?.Dispose();
            _manualOpCts = null;
            UpdateAutoButtons(_runtime?.AutoEnabled == true);
        }
    }

    void OnCancelAutoClick(object sender, RoutedEventArgs e)
    {
        _manualOpCts?.Cancel();
        _runtime?.CancelAutoUpdate();
        _toggleSyncing = true;
        AutoUpdateToggle.IsChecked = false;
        _toggleSyncing = false;
        AutoStatusText.Text = "Автообновление отменено.";
        AutoStatusText.Foreground = (Brush)FindResource("WarningBrush");
        AutoDetailText.Text = "Текущая операция остановлена; активная версия не изменилась. " +
                              "Включите переключатель заново, чтобы возобновить фоновые проверки.";
        CancelAutoButton.Visibility = Visibility.Collapsed;
    }

    CardParts AddCard(string title, string pendingDetail)
    {
        var panel = new Border
        {
            Background = (Brush)FindResource("PanelBrush"),
            BorderBrush = (Brush)FindResource("PanelBorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 12, 14, 12),
            Margin = new Thickness(0, 0, 0, 10),
        };

        var stack = new StackPanel();

        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var dot = new Ellipse
        {
            Width = 9,
            Height = 9,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 9, 0),
            Fill = (Brush)FindResource("MutedBrush"),
        };
        Grid.SetColumn(dot, 0);

        var titleText = new TextBlock
        {
            Text = title,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(titleText, 1);

        var stateText = new TextBlock
        {
            Text = "Проверка…",
            FontSize = 11.5,
            Foreground = (Brush)FindResource("MutedBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0),
        };
        Grid.SetColumn(stateText, 2);

        header.Children.Add(dot);
        header.Children.Add(titleText);
        header.Children.Add(stateText);
        stack.Children.Add(header);

        var headline = new TextBlock
        {
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(18, 6, 0, 0),
            Foreground = (Brush)FindResource("TextBrush"),
        };
        stack.Children.Add(headline);

        var detail = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(18, 4, 0, 0),
            Foreground = (Brush)FindResource("MutedBrush"),
            Text = pendingDetail,
        };
        stack.Children.Add(detail);

        // Ссылка на источник и «Скопировать ссылку» — разные элементы: копирование
        // становится доступным, если Windows не открыла ссылку.
        var linkRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(18, 6, 0, 0),
        };

        var link = new Button
        {
            Style = (Style)FindResource("LinkButton"),
            Margin = new Thickness(0),
            Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        link.Click += OnLinkClick;
        linkRow.Children.Add(link);

        var copyLink = new Button
        {
            Style = (Style)FindResource("SmallButton"),
            Content = "Скопировать ссылку",
            Margin = new Thickness(12, 0, 0, 0),
            Height = 24,
            FontSize = 11,
            Padding = new Thickness(8, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        copyLink.Click += OnCopyLinkClick;
        linkRow.Children.Add(copyLink);

        stack.Children.Add(linkRow);

        panel.Child = stack;
        ItemsHost.Children.Add(panel);

        return new CardParts { Dot = dot, StateText = stateText, Headline = headline, Detail = detail, Link = link, CopyLink = copyLink };
    }

    /// <summary>Результат одного источника arrived; вызывается из фонового потока.</summary>
    public void ReportItem(UpdateItem item)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => ReportItem(item)), DispatcherPriority.Background);
            return;
        }

        if (!_cards.TryGetValue(item.Title, out var card))
            return;

        (Brush brush, string state) = item.State switch
        {
            UpdateItemState.Ok => ((Brush)FindResource("SuccessBrush"), "Проверено"),
            UpdateItemState.Attention => ((Brush)FindResource("WarningBrush"), "Внимание"),
            _ => ((Brush)FindResource("ErrorBrush"), "Не удалось проверить"),
        };

        card.Dot.Fill = brush;
        card.StateText.Text = state;
        card.StateText.Foreground = brush;
        card.Headline.Text = item.Headline;
        card.Detail.Text = string.Join(" ", new[] { item.Detail, item.Error }.Where(s => !string.IsNullOrEmpty(s)));

        if (!string.IsNullOrEmpty(item.LinkUrl))
        {
            card.Link.Content = item.LinkText ?? item.LinkUrl;
            card.Link.Tag = item.LinkUrl;
            card.Link.Visibility = Visibility.Visible;
            // Копирование адреса доступно у каждой ссылки постоянно: не у каждой
            // машины браузер по умолчанию открывается сразу, адрес всегда под рукой.
            card.CopyLink.Tag = item.LinkUrl;
            card.CopyLink.Visibility = Visibility.Visible;
        }
        else
        {
            card.Link.Visibility = Visibility.Collapsed;
            card.CopyLink.Visibility = Visibility.Collapsed;
        }
    }

    public void ReportComplete(UpdateReport report)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => ReportComplete(report)), DispatcherPriority.Background);
            return;
        }

        StatusText.Text = $"Проверено: {report.CheckedAt.LocalDateTime:dd.MM.yyyy HH:mm:ss}. " +
                          "Ничего не установлено и не изменено.";
        StatusText.Foreground = (Brush)FindResource("MutedBrush");
    }

    public void ReportCancelled()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(ReportCancelled), DispatcherPriority.Background);
            return;
        }

        StatusText.Text = "Проверка отменена (окно закрыто).";
        StatusText.Foreground = (Brush)FindResource("MutedBrush");
    }

    /// <summary>
    /// Кнопка ссылки: открывает фактический HTTPS-адрес из Tag в браузере Windows по
    /// умолчанию и проверяет, что обработчик действительно запустился и не аварийно
    /// завершился (ShellExecute возвращает успех даже при падении обработчика). Если
    /// ссылка не открылась — показывает причину и делает доступной кнопку
    /// «Скопировать ссылку» этой же карточки.
    /// </summary>
    async void OnLinkClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string url }) return;
        var card = FindCardByButton(sender);

        StatusText.Text = "Проверяю, открылся ли браузер по умолчанию…";
        StatusText.Foreground = (Brush)FindResource("MutedBrush");

        LinkOperationResult result;
        try
        {
            // Проверка ждёт появления и завершения процесса обработчика — вне UI-потока.
            result = await Task.Run(() => _linkHandler.OpenWithVerificationAsync(url));
        }
        catch (Exception ex)
        {
            result = LinkOperationResult.Fail($"Не удалось проверить запуск браузера: {ex.Message}");
        }

        if (result.Succeeded)
        {
            SetStatusText($"Ссылка открыта в браузере по умолчанию: {url}", success: true);
            // Кнопка копирования остаётся доступной и после успешного открытия.
            return;
        }

        SetStatusText(result.Error ?? "Не удалось открыть ссылку.", success: false);
        if (card is not null)
        {
            card.CopyLink.Tag = url;
            card.CopyLink.Visibility = Visibility.Visible;
        }
    }

    /// <summary>Копирование фактического адреса ссылки в буфер обмена.</summary>
    void OnCopyLinkClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string url }) return;

        var result = _linkHandler.Copy(url);
        SetStatusText(result.Succeeded
            ? $"Ссылка скопирована в буфер обмена: {url}"
            : result.Error ?? "Не удалось скопировать ссылку.",
            success: result.Succeeded);
    }

    CardParts? FindCardByButton(object button) =>
        _cards.Values.FirstOrDefault(c => ReferenceEquals(c.Link, button) || ReferenceEquals(c.CopyLink, button));

    void SetStatusText(string text, bool success)
    {
        if (StatusText is null) return;
        StatusText.Text = text;
        StatusText.Foreground = (Brush)FindResource(success ? "SuccessBrush" : "ErrorBrush");
    }

    void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    // Служебные свойства для smoke-отчёта (конструирование панели автообновления).
    internal bool AutoTogglePresent => AutoUpdateToggle is not null;
    internal string AutoVersionInfo => ActiveVersionText.Text;
    internal bool RollbackButtonPresent => RollbackButton is not null;
    internal bool UpdateBasaltButtonPresent => UpdateBasaltButton is not null;
    internal bool CopyLinkButtonPresent => _cards.Values.Any(c => c.CopyLink is not null);
    // Текст статуса и подсказки рядом с кнопкой для smoke-отчёта (рендер версии
    // и причины отказа проверяется без захвата рабочего стола).
    internal string UpdateBasaltHintTextForSmoke => UpdateBasaltHintText.Text;
    internal string AutoStatusTextForSmoke => AutoStatusText.Text;
    // Кнопка копирования видна у каждой карточки со ссылкой (проверяется smoke-отчётом).
    internal bool CopyLinkVisibleWithLink =>
        _cards.Values.Any(c => c.Link.Visibility == Visibility.Visible
            && c.CopyLink.Visibility == Visibility.Visible);
}