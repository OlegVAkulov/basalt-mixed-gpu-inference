using QwenLauncher.Core;

namespace QwenLauncher;

/// <summary>
/// Рантайм автообновления для окна: локальное хранилище (указатель активной версии,
/// состояние, журнал), сценарии из updates-scenarios.local.json, ворота простоя
/// по состоянию контроллера и восстановление прерванных операций после перезапуска.
/// Рабочий профиль Basalt и Harness не изменяются.
/// </summary>
public sealed class LauncherUpdateRuntime : IDisposable
{
    readonly QwenController _controller;
    readonly BasaltProfile? _profile;
    readonly CancellationTokenSource _cts = new();

    public LauncherDataStore Store { get; }
    public AutoUpdater Updater { get; }
    public ActiveVersionRecord? ActiveVersion { get; private set; }

    /// <summary>Пометка о восстановлении прерванной операции (показывается в окне).</summary>
    public string? RecoveryNote { get; private set; }

    public LauncherUpdateRuntime(QwenController controller)
    {
        _controller = controller;
        _profile = controller.Profile;

        Store = new LauncherDataStore(LauncherDataStore.ResolveDefaultDirectory(_profile));

        // Активная версия: сначала локальный указатель; при первом запуске —
        // определение по рабочему профилю (только чтение метаданных скрипта запуска).
        ActiveVersion = Store.LoadActiveVersion();
        if (ActiveVersion is null && _profile is not null)
        {
            var discovered = ActiveVersionDiscovery.TryDiscover(_profile);
            if (discovered is not null)
            {
                Store.SaveActiveAtomic(discovered, null);
                ActiveVersion = discovered;
                Store.AppendJournal("startup", "discovery", "ok",
                    $"Активная версия определена по рабочему профилю: Basalt {discovered.Version} " +
                    $"(сборка {CandidateBuilder.Short(discovered.BuildRevision)}).");
            }
        }

        var config = ScenarioConfiguration.Load(Store.Directory);
        var builder = new CandidateBuilder(new ScriptEngineBuildScenario(config.Build), Store);
        var verifier = new ScriptComparisonScenario(config.Compare);
        var switcher = new ScriptEngineSwitchScenario(config.Switch);

        Updater = new AutoUpdater(
            Store,
            _profile ?? EmptyProfile(),
            builder,
            verifier,
            switcher,
            new ControllerIdleGate(_controller),
            new WorkingPortProbe(_profile ?? EmptyProfile(), _controller.Options),
            options: new AutoUpdateOptions { TestPort = 18132 });

        Updater.StatusChanged += _ => RefreshActiveVersion();
    }

    static BasaltProfile EmptyProfile() => new()
    {
        BaseUrl = "http://127.0.0.1:18131",
        Model = ControlQueryDefaults.ModelAlias,
        MaxContext = ControlQueryDefaults.MaxContext,
        HarnessProfile = "служебный",
        LauncherPath = "",
    };

    public bool AutoEnabled => Store.LoadState().AutoEnabled;

    /// <summary>Включает или выключает автообновление (сохраняется локально).</summary>
    public void SetAutoEnabled(bool enabled)
    {
        Store.MutateState(s => s.WithAutoEnabled(enabled));
        Store.AppendJournal("settings", "auto", enabled ? "on" : "off",
            enabled ? "Включено владельцем." : "Выключено владельцем.");
        if (enabled) Updater.StartLoop();
        else Updater.StopLoop();
    }

    /// <summary>Возобновляет фоновый цикл, если автообновление было включено.</summary>
    public void ResumeIfEnabled()
    {
        if (AutoEnabled) Updater.StartLoop();
    }

    /// <summary>Восстановление прерванной операции после перезапуска приложения.</summary>
    public async Task RecoverAsync()
    {
        try
        {
            var status = await Updater.RecoverAsync(_cts.Token).ConfigureAwait(false);
            if (status is not null)
                RecoveryNote = $"{status.Headline}. {status.Detail}".Trim();
        }
        catch (OperationCanceledException)
        {
            // приложение закрывается
        }
        catch (Exception ex)
        {
            RecoveryNote = $"Восстановление прерванной операции не выполнено: {ex.Message}";
        }
    }

    /// <summary>Отмена текущей операции: фоновый цикл останавливается, режим выключается.</summary>
    public void CancelAutoUpdate()
    {
        Updater.StopLoop();
        Store.MutateState(s => s.WithAutoEnabled(false));
        Store.AppendJournal("settings", "auto", "cancelled", "Операция автообновления отменена владельцем.");
    }

    public void RefreshActiveVersion()
    {
        ActiveVersion = Store.LoadActiveVersion();
    }

    public void Dispose()
    {
        _cts.Cancel();
        _cts.Dispose();
        Updater.Dispose();
    }
}

/// <summary>
/// Ворота простоя рабочего профиля: применение обновления требует, чтобы рабочий
/// запрос не выполнялся, модель была выгружена, а тестовый порт был свободен.
/// </summary>
sealed class ControllerIdleGate : IIdleGate
{
    readonly QwenController _controller;
    readonly int _testPort;

    public ControllerIdleGate(QwenController controller, int testPort = 18132)
    {
        _controller = controller;
        _testPort = testPort;
    }

    public Task<IdleCheck> CheckAsync(CancellationToken ct)
    {
        if (_controller.Profile is null)
            return Task.FromResult(new IdleCheck(false, "рабочий профиль не загружен"));

        if (_controller.IsOperationRunning)
            return Task.FromResult(new IdleCheck(false, "идёт операция запуска или остановки модели"));

        var snapshot = _controller.LastSnapshot;
        if (snapshot is null)
        {
            var phase = _controller.Current.Phase;
            if (phase is LauncherPhase.Initializing)
                return Task.FromResult(new IdleCheck(false, "состояние модели ещё не проверено"));
            // Сервер не отвечает или ошибка конфигурации: модель точно не загружена.
            if (phase is LauncherPhase.ServerDown or LauncherPhase.ConfigError or LauncherPhase.OperationFailed)
                return Task.FromResult(new IdleCheck(true, null));
            return Task.FromResult(new IdleCheck(false, "состояние модели не определено"));
        }

        if (snapshot.Loaded)
            return Task.FromResult(new IdleCheck(false, "модель используется: loaded=true"));
        if (snapshot.Loading)
            return Task.FromResult(new IdleCheck(false, "идёт загрузка модели"));

        if (BasaltClient.IsPortListening(_testPort))
            return Task.FromResult(new IdleCheck(false, $"занят тестовый порт {_testPort} (контрольное сравнение)"));

        return Task.FromResult(new IdleCheck(true, null));
    }
}

/// <summary>
/// Проверка рабочего порта после переключения: ожидает loaded=true и сверяет
/// контракт профиля (сервис, alias, контекст 500 000, Vision). Размещение на двух
/// картах подтверждается сценарием переключения (журнал запуска движка).
/// </summary>
sealed class WorkingPortProbe : IEngineProbe
{
    readonly BasaltProfile _profile;
    readonly QwenControllerOptions _options;

    public WorkingPortProbe(BasaltProfile profile, QwenControllerOptions? options)
    {
        _profile = profile;
        _options = options ?? new QwenControllerOptions();
    }

    public async Task<EngineProbeOutcome> ProbeAsync(CancellationToken ct)
    {
        using var client = new BasaltClient(_profile);
        var deadline = DateTimeOffset.UtcNow.Add(_options.LoadTimeout);
        var lastError = "Сервер не ответил на GET /health.";

        while (DateTimeOffset.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(_options.HealthTimeout);
            var probe = await client.ProbeHealthAsync(timeout.Token).ConfigureAwait(false);

            switch (probe.Kind)
            {
                case ProbeKind.Ok:
                {
                    var snapshot = probe.Snapshot!;
                    var verdict = snapshot.Verify(_profile);
                    if (verdict != HealthVerdict.Ok)
                        return new EngineProbeOutcome(false, snapshot.DescribeMismatch(_profile), snapshot);
                    if (snapshot.Loaded)
                        return new EngineProbeOutcome(true, null, snapshot);
                    lastError = "Сервер отвечает, но модель ещё не загружена (loaded=false).";
                    break;
                }

                case ProbeKind.Unreachable:
                    lastError = probe.Error ?? "Сервер не отвечает.";
                    break;

                default:
                    return new EngineProbeOutcome(false,
                        $"Порт {_profile.Port} отвечает несовместимым сервисом: {probe.Error}.", null);
            }

            try { await Task.Delay(_options.PollInterval, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { throw; }
        }

        return new EngineProbeOutcome(false,
            $"Готовность кандидата не подтвердилась за {_options.LoadTimeout.TotalMinutes:F0} мин: {lastError}", null);
    }
}