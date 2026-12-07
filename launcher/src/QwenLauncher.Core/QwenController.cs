using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace QwenLauncher.Core;

public enum LauncherPhase
{
    /// <summary>Первичная проверка сервера ещё не завершена.</summary>
    Initializing,
    /// <summary>Сервер не отвечает, порт свободен — модель можно запустить.</summary>
    ServerDown,
    /// <summary>Сервер отвечает, модель выгружена.</summary>
    Unloaded,
    /// <summary>Модель загружена и готова к работе.</summary>
    Ready,
    /// <summary>Идёт запуск скрипта сервера в отдельном процессе.</summary>
    StartingServer,
    /// <summary>Скрипт запущен, ждём первый ответ GET /health.</summary>
    WaitingForServer,
    /// <summary>Идёт загрузка модели.</summary>
    LoadingModel,
    /// <summary>Идёт выгрузка модели.</summary>
    UnloadingModel,
    /// <summary>Последняя операция завершилась ошибкой (причина в ErrorReason).</summary>
    OperationFailed,
    /// <summary>Не найдён или некорректен файл настроек.</summary>
    ConfigError,
}

public sealed record UiState(
    LauncherPhase Phase,
    string Headline,
    string? Detail,
    string? ErrorReason,
    double? ProgressPercent,
    bool IsBusy,
    DateTimeOffset? LastChecked)
{
    public bool HasPercent => ProgressPercent.HasValue;
}

public sealed class QwenControllerOptions
{
    public TimeSpan RefreshInterval { get; init; } = TimeSpan.FromSeconds(3);
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromMilliseconds(1500);
    public TimeSpan HealthTimeout { get; init; } = TimeSpan.FromSeconds(4);
    public TimeSpan ColdStartTimeout { get; init; } = TimeSpan.FromMinutes(20);
    public TimeSpan LoadTimeout { get; init; } = TimeSpan.FromMinutes(20);
    public TimeSpan UnloadTimeout { get; init; } = TimeSpan.FromMinutes(2);
}

/// <summary>
/// Машина состояний «Запустить/Остановить». Все сетевые операции асинхронные,
/// окно остаётся отзывчивым; повторные клики отклоняются семафором операций.
/// Закрытие окна не отправляет выгрузку и не убивает процессы.
/// </summary>
public sealed class QwenController : IDisposable
{
    readonly BasaltProfile? _profile;
    readonly BasaltClient? _client;
    readonly ServerLauncher _launcher = new();
    readonly QwenControllerOptions _options;
    readonly SemaphoreSlim _operationGate = new(1, 1);
    readonly object _stateLock = new();

    CancellationTokenSource? _refreshCts;
    CancellationTokenSource? _activeCts;
    Task? _refreshLoop;
    UiState _state;

    public event Action<UiState>? StateChanged;

    public QwenControllerOptions Options => _options;
    public BasaltProfile? Profile => _profile;
    public Process? LauncherProcess => _launcher.Process;
    public string AddressText => _profile?.HarnessAddress ?? "адрес не задан";
    public string ModelAlias => _profile?.Model ?? "—";

    /// <summary>Идёт ли сейчас операция запуска/остановки (повторный клик отклоняется).</summary>
    public bool IsOperationRunning => _operationGate.CurrentCount == 0;

    /// <summary>Последний снимок /health рабочего сервера (для проверки простоя при переключении).</summary>
    public HealthSnapshot? LastSnapshot
    {
        get { lock (_stateLock) return _lastSnapshot; }
    }

    HealthSnapshot? _lastSnapshot;

    public UiState Current
    {
        get { lock (_stateLock) return _state; }
    }

    /// <summary>Конструктор для приложения: читает basalt-profile.local.json; при ошибке — состояние ConfigError.</summary>
    public static QwenController FromConfig(QwenControllerOptions? options = null)
    {
        try
        {
            var profile = BasaltProfile.Load();
            return new QwenController(profile, new BasaltClient(profile), options);
        }
        catch (Exception ex)
        {
            var controller = new QwenController(options);
            controller.SetState(LauncherPhase.ConfigError, "Ошибка конфигурации", null, ex.Message, null, false, null);
            return controller;
        }
    }

    /// <summary>Служебный конструктор (только состояние ошибки конфигурации).</summary>
    QwenController(QwenControllerOptions? options)
    {
        _options = options ?? new QwenControllerOptions();
        _state = new UiState(LauncherPhase.ConfigError, "Ошибка конфигурации", null, null, null, false, null);
    }

    /// <summary>Основной конструктор для тестов и приложения.</summary>
    public QwenController(BasaltProfile profile, BasaltClient client, QwenControllerOptions? options = null)
    {
        _profile = profile;
        _client = client;
        _options = options ?? new QwenControllerOptions();
        _state = new UiState(LauncherPhase.Initializing, "Проверка сервера…", null, null, null, false, null);
    }

    // ------------------------------------------------------------------ автообновление

    /// <summary>
    /// Фоновый цикл: если пользователь не выполняет операцию, состояние обновляется,
    /// в том числе когда модель загрузили или выгрузили извне.
    /// </summary>
    public void StartAutoRefresh()
    {
        if (_client is null || _refreshLoop is not null) return;
        _refreshCts = new CancellationTokenSource();
        var token = _refreshCts.Token;
        _refreshLoop = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await RefreshAsync(token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                try { await Task.Delay(_options.RefreshInterval, token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }, CancellationToken.None);
    }

    public void StopAutoRefresh()
    {
        _refreshCts?.Cancel();
    }

    async Task RefreshAsync(CancellationToken ct)
    {
        // Пока идёт операция — состояние принадлежит ей.
        if (_operationGate.CurrentCount == 0) return;

        // Ошибки последней операции «липкие»: не затираются фоновой проверкой,
        // пока пользователь не повторит запуск/остановку.
        var current = Current;
        if (current.Phase is LauncherPhase.OperationFailed or LauncherPhase.ConfigError) return;

        var profile = _profile!;
        var probe = await ProbeAsync(ct).ConfigureAwait(false);
        var now = DateTimeOffset.Now;

        switch (probe.Kind)
        {
            case ProbeKind.Ok:
            {
                var snapshot = probe.Snapshot!;
                var verdict = snapshot.Verify(profile);
                if (verdict != HealthVerdict.Ok)
                {
                    SetState(LauncherPhase.OperationFailed, "Проблема с сервером", null,
                        snapshot.DescribeMismatch(profile), null, false, now);
                    return;
                }

                if (snapshot.Loaded) SetReady(snapshot, now);
                else if (snapshot.Loading)
                    SetState(LauncherPhase.LoadingModel, "Загрузка модели…",
                        "Модель загружается извне.", null, snapshot.Percent, false, now);
                else
                    SetState(LauncherPhase.Unloaded, "Сервер работает — модель выгружена",
                        "Чтобы загрузить модель, нажмите «Запустить Qwen».", null, null, false, now);
                break;
            }

            case ProbeKind.Unreachable:
            {
                var portBusy = BasaltClient.IsPortListening(profile.Port);
                var detail = portBusy
                    ? $"Нет ответа на GET /health. Порт {profile.Port} занят другим сервисом."
                    : $"Нет ответа на GET /health. Порт {profile.Port} свободен — модель можно запустить.";
                SetState(LauncherPhase.ServerDown, "Сервер не отвечает", detail, null, null, false, now);
                break;
            }

            default:
                SetState(LauncherPhase.OperationFailed, "Проблема с сервером", null,
                    IncompatibleServiceText(profile, probe), null, false, now);
                break;
        }
    }

    // ------------------------------------------------------------------ операции

    /// <summary>«Запустить Qwen». Возвращает false, если операция уже идёт (повторный клик).</summary>
    public async Task<bool> StartAsync()
    {
        if (_client is null || _profile is null) return false;
        if (!await _operationGate.WaitAsync(0).ConfigureAwait(false)) return false;

        var cts = new CancellationTokenSource();
        _activeCts = cts;
        try
        {
            await RunStartFlowAsync(cts.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false; // окно закрывается — состояние модели не меняем
        }
        finally
        {
            cts.Dispose();
            _activeCts = null;
            _operationGate.Release();
        }
    }

    /// <summary>«Остановить». Возвращает false, если операция уже идёт (повторный клик).</summary>
    public async Task<bool> StopAsync()
    {
        if (_client is null || _profile is null) return false;
        if (!await _operationGate.WaitAsync(0).ConfigureAwait(false)) return false;

        var cts = new CancellationTokenSource();
        _activeCts = cts;
        try
        {
            await RunStopFlowAsync(cts.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        finally
        {
            cts.Dispose();
            _activeCts = null;
            _operationGate.Release();
        }
    }

    async Task RunStartFlowAsync(CancellationToken ct)
    {
        var profile = _profile!;

        // Шаг 1. добиться сервера, отвечающего штатному /health (при необходимости — холодный запуск скрипта).
        var serverDeadline = DateTimeOffset.UtcNow.Add(_options.ColdStartTimeout);
        HealthSnapshot? snapshot = null;
        while (snapshot is null)
        {
            ct.ThrowIfCancellationRequested();
            var probe = await ProbeAsync(ct).ConfigureAwait(false);

            switch (probe.Kind)
            {
                case ProbeKind.Ok:
                    var verdict = probe.Snapshot!.Verify(profile);
                    if (verdict != HealthVerdict.Ok)
                    {
                        Fail("Запуск не выполнен", probe.Snapshot.DescribeMismatch(profile));
                        return;
                    }
                    snapshot = probe.Snapshot;
                    break;

                case ProbeKind.InvalidPayload:
                case ProbeKind.HttpError:
                    Fail("Запуск не выполнен", IncompatibleServiceText(profile, probe));
                    return;

                default: // Unreachable — сервер не отвечает.
                    if (BasaltClient.IsPortListening(profile.Port))
                    {
                        Fail("Запуск не выполнен",
                            $"Порт {profile.Port} занят сервисом, который не отвечает на GET /health. " +
                            $"Запасные порты не используются — освободите порт {profile.Port}.");
                        return;
                    }

                    if (DateTimeOffset.UtcNow >= serverDeadline)
                    {
                        Fail("Запуск не выполнен",
                            $"Сервер не поднялся за {FormatDuration(_options.ColdStartTimeout)}. " +
                            $"Проверьте состояние Basalt на {profile.HarnessAddress}.");
                        return;
                    }

                    // Холодный запуск: скрипт отдельным процессом, аргументы списком.
                    if (!_launcher.TryStart(profile, out var launchError))
                    {
                        Fail("Запуск не выполнен", $"Не удалось запустить локальный сервер. {launchError}");
                        return;
                    }

                    SetState(LauncherPhase.StartingServer, "Запуск сервера…",
                        $"Выполняется {Path.GetFileName(profile.LauncherPath)} в отдельном процессе.", null, null, true, DateTimeOffset.Now);

                    SetState(LauncherPhase.WaitingForServer, "Ожидание сервера…",
                        "Скрипт запускается; ожидается ответ GET /health.", null, null, true, DateTimeOffset.Now);

                    var waitOk = await WaitForServerAsync(ct, serverDeadline).ConfigureAwait(false);
                    if (waitOk is null) return; // ошибка уже показана

                    // Сервер поднялся: новый круг — сверка профиля и состояния модели.
                    break;
            }
        }

        // Шаг 2. привести модель к loaded=true.
        if (snapshot.Loaded)
        {
            SetReady(snapshot, DateTimeOffset.Now);
            return;
        }

        await RunLoadPhaseAsync(ct, snapshot).ConfigureAwait(false);
    }

    /// <summary>
    /// Загрузка модели: POST /v1/load отправляется ровно один раз в фоновой задаче,
    /// пока основной цикл опрашивает GET /health и обновляет прогресс. Операции
    /// выполняются параллельно с общим предельным временем (LoadTimeout), поэтому
    /// проценты видны ещё до ответа на POST. Опрос работает и при холодном старте,
    /// и если модель запущена извне (loading=true — POST не отправляется).
    /// Готовность подтверждается loaded=true и сверкой профиля, даже если сервер
    /// до этого показал 100%.
    /// </summary>
    async Task RunLoadPhaseAsync(CancellationToken ct, HealthSnapshot initial)
    {
        var profile = _profile!;
        var deadline = DateTimeOffset.UtcNow.Add(_options.LoadTimeout);
        var loadJson = JsonSerializer.Serialize(new { model = profile.Model });

        // POST ровно один раз; если модель уже загружается (извне или после холодного
        // старта) — не отправляем повторный запрос и только опрашиваем /health.
        var post = initial.Loading
            ? null
            : _client!.PostJsonAsync(profile.LoadUri, loadJson, ct);

        SetState(LauncherPhase.LoadingModel, "Загрузка модели…",
            initial.Loading
                ? "Модель уже загружается."
                : "Отправлен запрос POST /v1/load; ожидается loaded=true.",
            null, initial.Percent, true, DateTimeOffset.Now);

        var idleStreak = 0;
        var postChecked = post is null;

        while (DateTimeOffset.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            var probe = await ProbeAsync(ct).ConfigureAwait(false);

            switch (probe.Kind)
            {
                case ProbeKind.Ok:
                {
                    var snapshot = probe.Snapshot!;
                    var verdict = snapshot.Verify(profile);
                    if (verdict != HealthVerdict.Ok)
                    {
                        Fail("Запуск не выполнен", snapshot.DescribeMismatch(profile));
                        return;
                    }

                    if (snapshot.Loaded)
                    {
                        // Готовность: loaded=true + сверка профиля с контрактом.
                        SetReady(snapshot, DateTimeOffset.Now);
                        return;
                    }

                    if (snapshot.Loading) idleStreak = 0; else idleStreak++;
                    if (idleStreak > 6)
                    {
                        Fail("Запуск не выполнен",
                            "Сервер не начал загрузку модели: loaded=false, loading=false. Повторите попытку.");
                        return;
                    }

                    // Фактический percent сервера, включая 0%. Если сервер процент
                    // пока не отдаёт (percent=null), UI показывает индикатор
                    // неопределённого прогресса — цифры не выдумываем.
                    SetState(LauncherPhase.LoadingModel, "Загрузка модели…",
                        "Ожидание завершения загрузки (loaded=true).", null, snapshot.Percent, true, DateTimeOffset.Now);
                    break;
                }

                case ProbeKind.Unreachable:
                    Fail("Запуск не выполнен",
                        "Сервер пропал во время загрузки: " + probe.Error);
                    return;

                default:
                    Fail("Запуск не выполнен", IncompatibleServiceText(profile, probe));
                    return;
            }

            // Результат POST проверяется по мере готовности и не блокирует опрос:
            // ошибка отправки видна сразу, удержание ответа сервером — нет.
            if (post is not null && !postChecked && post.IsCompleted)
            {
                var result = await post.ConfigureAwait(false);
                postChecked = true;
                if (result.IsConflict)
                {
                    Fail("Запуск не выполнен",
                        "Сервер отклонил загрузку (HTTP 409): уже идёт другой запрос. Повторите позже.");
                    return;
                }
                if (!result.Succeeded)
                {
                    Fail("Запуск не выполнен",
                        result.Error is not null
                            ? $"Сервер не принял запрос загрузки: {result.Error}."
                            : $"Сервер не принял запрос загрузки: HTTP {result.StatusCode}.");
                    return;
                }
            }

            await Task.Delay(_options.PollInterval, ct).ConfigureAwait(false);
        }

        Fail("Запуск не выполнен",
            $"Модель не загрузилась за {FormatDuration(_options.LoadTimeout)}: " +
            $"проверьте сервер {profile.HarnessAddress}.");
    }

    async Task RunStopFlowAsync(CancellationToken ct)
    {
        var profile = _profile!;
        var probe = await ProbeAsync(ct).ConfigureAwait(false);

        switch (probe.Kind)
        {
            case ProbeKind.Ok:
            {
                var snapshot = probe.Snapshot!;
                var verdict = snapshot.Verify(profile);
                if (verdict != HealthVerdict.Ok)
                {
                    Fail("Остановка не выполнена", snapshot.DescribeMismatch(profile));
                    return;
                }

                if (!snapshot.Loaded)
                {
                    SetState(LauncherPhase.Unloaded, "Сервер работает — модель выгружена",
                        "Останавливать нечего: loaded=false.", null, null, false, DateTimeOffset.Now);
                    return;
                }

                SetState(LauncherPhase.UnloadingModel, "Выгрузка модели…",
                    "Отправлен запрос POST /v1/unload; ожидается loaded=false.", null, null, true, DateTimeOffset.Now);

                var loadJson = JsonSerializer.Serialize(new { model = profile.Model });
                var post = await _client!.PostJsonAsync(profile.UnloadUri, loadJson, ct).ConfigureAwait(false);
                if (post.IsConflict)
                {
                    Fail("Остановка не выполнена",
                        "Идёт другой запрос к серверу — выгрузка отклонена (HTTP 409). " +
                        "Не прерываем активную генерацию; повторите остановку позже.");
                    return;
                }
                if (!post.Succeeded)
                {
                    Fail("Остановка не выполнена",
                        post.Error is not null
                            ? $"Сервер не принял запрос выгрузки: {post.Error}."
                            : $"Сервер не принял запрос выгрузки: HTTP {post.StatusCode}.");
                    return;
                }

                var unloaded = await WaitUntilUnloadedAsync(ct).ConfigureAwait(false);
                if (!unloaded) return;

                SetState(LauncherPhase.Unloaded, "Модель выгружена",
                    $"Сервер Basalt продолжает работать на {profile.HarnessAddress}.", null, null, false, DateTimeOffset.Now);
                break;
            }

            case ProbeKind.Unreachable:
                Fail("Остановка не выполнена",
                    "Сервер не отвечает — останавливать нечего. Проверьте, запущен ли Basalt.");
                break;

            default:
                Fail("Остановка не выполнена", IncompatibleServiceText(profile, probe));
                break;
        }
    }

    // ------------------------------------------------------------------ ожидание состояний сервера

    /// <summary>
    /// Ждёт первого корректного ответа /health после запуска скрипта. Штатный
    /// Start-Qwen4.ps1 запускает Basalt отдельным процессом и может завершиться
    /// с кодом 0 до первого HTTP-ответа — в этом случае ожидание продолжается
    /// до таймаута. При ненулевом коде завершения показывается полезная ошибка
    /// (код и последние строки вывода скрипта).
    /// </summary>
    async Task<HealthSnapshot?> WaitForServerAsync(CancellationToken ct, DateTimeOffset deadline)
    {
        var profile = _profile!;
        var notReadyStreak = 0;
        var scriptExitedCleanly = false;

        while (DateTimeOffset.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();

            var process = _launcher.Process;
            if (process is { HasExited: true } && !scriptExitedCleanly)
            {
                var exitCode = _launcher.ExitCode;
                if (exitCode == 0)
                {
                    // Скрипт завершился с кодом 0 до первого HTTP-ответа: возможно,
                    // Basalt запущен отдельным процессом и поднимается медленно.
                    scriptExitedCleanly = true;
                }
                else
                {
                    var tail = _launcher.OutputTail;
                    var tailText = string.IsNullOrWhiteSpace(tail)
                        ? ""
                        : $" Последние строки вывода:{Environment.NewLine}{tail}";
                    Fail("Запуск не выполнен",
                        $"Скрипт запуска завершился с кодом {exitCode} до готовности сервера.{tailText}");
                    return null;
                }
            }

            var probe = await ProbeAsync(ct).ConfigureAwait(false);
            if (probe.Kind == ProbeKind.Ok)
            {
                notReadyStreak = 0;
                return probe.Snapshot;
            }

            if (probe.Kind is ProbeKind.InvalidPayload or ProbeKind.HttpError)
            {
                Fail("Запуск не выполнен", IncompatibleServiceText(profile, probe));
                return null;
            }

            notReadyStreak++;
            await Task.Delay(_options.PollInterval, ct).ConfigureAwait(false);
        }

        var pidInfo = scriptExitedCleanly
            ? $"Процесс скрипта завершился с кодом 0, но сервер не поднялся — возможно, Basalt запущен отдельным процессом и ещё стартует."
            : _launcher.Process is { HasExited: false } p
                ? $"Процесс скрипта (PID {p.Id}) всё ещё работает — возможно, загрузка идёт медленно."
                : "Процесс скрипта завершился.";
        Fail("Запуск не выполнен",
            $"Сервер не ответил на GET /health за {FormatDuration(_options.ColdStartTimeout)}. {pidInfo}");
        return null;
    }

    /// <summary>Ждёт подтверждения loaded=false после штатной выгрузки.</summary>
    async Task<bool> WaitUntilUnloadedAsync(CancellationToken ct)
    {
        var profile = _profile!;
        var deadline = DateTimeOffset.UtcNow.Add(_options.UnloadTimeout);

        while (DateTimeOffset.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            var probe = await ProbeAsync(ct).ConfigureAwait(false);

            switch (probe.Kind)
            {
                case ProbeKind.Ok:
                {
                    var snapshot = probe.Snapshot!;
                    var verdict = snapshot.Verify(profile);
                    if (verdict != HealthVerdict.Ok)
                    {
                        Fail("Остановка не выполнена", snapshot.DescribeMismatch(profile));
                        return false;
                    }
                    if (!snapshot.Loaded) return true;
                    break;
                }

                case ProbeKind.Unreachable:
                    Fail("Остановка не выполнена",
                        "Сервер пропал во время выгрузки: " + probe.Error);
                    return false;

                default:
                    Fail("Остановка не выполнена", IncompatibleServiceText(profile, probe));
                    return false;
            }

            await Task.Delay(_options.PollInterval, ct).ConfigureAwait(false);
        }

        Fail("Остановка не выполнена",
            $"Выгрузка не подтвердилась за {FormatDuration(_options.UnloadTimeout)} (loaded не стал false).");
        return false;
    }

    // ------------------------------------------------------------------ вспомогательное

    async Task<ProbeResult> ProbeAsync(CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(_options.HealthTimeout);
        var probe = await _client!.ProbeHealthAsync(timeoutCts.Token).ConfigureAwait(false);
        if (probe.Kind == ProbeKind.Ok && probe.Snapshot is { } snapshot)
        {
            lock (_stateLock) _lastSnapshot = snapshot;
        }
        return probe;
    }

    static string IncompatibleServiceText(BasaltProfile profile, ProbeResult probe)
    {
        var hint = probe.Kind == ProbeKind.HttpError
            ? $"GET /health вернул HTTP {probe.StatusCode}"
            : "ответ /health не является JSON Basalt";
        return $"Порт {profile.Port} занят несовместимым сервисом: {hint}. " +
               $"Ожидался Basalt на {profile.HarnessAddress}. Запасные порты не используются.";
    }

    /// <summary>Человекочитаемая длительность: секунды для коротких таймаутов, минуты для длинных.</summary>
    static string FormatDuration(TimeSpan ts) => ts.TotalMinutes >= 1
        ? $"{ts.TotalMinutes:F0} мин"
        : $"{ts.TotalSeconds:F1} с";

    void SetReady(HealthSnapshot snapshot, DateTimeOffset now)
    {
        var ru = CultureInfo.GetCultureInfo("ru-RU");
        var context = snapshot.MaxContext?.ToString("N0", ru) ?? "—";
        var vision = snapshot.Images == true ? "включён" : "выключен";
        SetState(LauncherPhase.Ready, "Модель загружена и готова",
            $"Сервис: {BasaltProfile.ExpectedService} · Контекст: {context} · Vision: {vision}",
            null, null, false, now);
    }

    void Fail(string headline, string reason)
    {
        SetState(LauncherPhase.OperationFailed, headline, null, reason, null, false, DateTimeOffset.Now);
    }

    void SetState(LauncherPhase phase, string headline, string? detail, string? errorReason,
        double? progressPercent, bool isBusy, DateTimeOffset? lastChecked)
    {
        var state = new UiState(phase, headline, detail, errorReason, progressPercent, isBusy, lastChecked);
        lock (_stateLock) _state = state;
        StateChanged?.Invoke(state);
    }

    public void Dispose()
    {
        _refreshCts?.Cancel();
        _activeCts?.Cancel();
        _client?.Dispose();
        _launcher.Dispose();
        // Намеренно: не отправляем выгрузку и не убиваем процессы — закрытие окна
        // не должно менять состояние модели.
    }
}
