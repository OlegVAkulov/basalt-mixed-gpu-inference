using System.Text.Json;

namespace QwenLauncher.Core;

public enum AutoUpdateStage
{
    Idle,
    CheckingRelease,
    PreparingCandidate,
    VerifyingCandidate,
    /// <summary>Модель используется или занят тестовый порт: этап возобновляется в простое.</summary>
    WaitingForIdle,
    Applying,
    VerifyingActive,
    Completed,
    Failed,
    RolledBack,
    Cancelled,
    /// <summary>Тот же релиз уже обработан: до изменения входов или явного повтора.</summary>
    Skipped,
    /// <summary>Восстановление прерванной операции после перезапуска приложения.</summary>
    Recovery,
}

/// <summary>Состояние автообновления для интерфейса.</summary>
public sealed class AutoUpdateStatus
{
    public required AutoUpdateStage Stage { get; init; }
    public required string Headline { get; init; }
    public string? Detail { get; init; }
    public string? WaitingReason { get; init; }
    /// <summary>Конкретный блокирующий этап, если обновление заблокировано.</summary>
    public string? BlockingStage { get; init; }
    public string? Error { get; init; }
    public ActiveVersionRecord? ActiveVersion { get; init; }
    public CandidateManifest? Candidate { get; init; }
    public ComparisonReport? Comparison { get; init; }
    public bool IsRunning { get; init; }
    public DateTimeOffset UpdatedAt { get; init; } = DateTimeOffset.Now;
}

/// <summary>Проверка простоя рабочего профиля для применения обновления.</summary>
public sealed record IdleCheck(bool IsIdle, string? Reason);

/// <summary>Ворота простоя: модель выгружена, рабочий запрос не выполняется, тестовый порт свободен.</summary>
public interface IIdleGate
{
    Task<IdleCheck> CheckAsync(CancellationToken ct);
}

/// <summary>Результат проверки рабочего порта после запуска движка.</summary>
public sealed record EngineProbeOutcome(bool Success, string? Error, HealthSnapshot? Snapshot);

/// <summary>Проверка рабочего порта: контракт и готовность после переключения.</summary>
public interface IEngineProbe
{
    Task<EngineProbeOutcome> ProbeAsync(CancellationToken ct);
}

/// <summary>Запрос переключения рабочего движка на целевую версию.</summary>
public sealed record EngineSwitchRequest(ActiveVersionRecord Target, ActiveVersionRecord? Previous, int Port, string Reason);

/// <summary>Результат переключения движка.</summary>
public sealed record EngineSwitchResult(bool Success, string? Error, string? LogTail, int? ProcessId);

/// <summary>Сценарий переключения рабочего движка (проверенный локальный сценарий с фиксированными аргументами).</summary>
public interface IEngineSwitchScenario
{
    Task<EngineSwitchResult> SwitchAsync(EngineSwitchRequest request, CancellationToken ct);
}

/// <summary>Сведения о последнем стабильном релизе с закреплённым коммитом.</summary>
public sealed record ReleaseInfo(string Tag, string Commit, string PublishedAtText, string HtmlUrl);

public sealed record ReleaseFetchResult(ReleaseInfo? Info, string? Error);

public sealed class AutoUpdateOptions
{
    /// <summary>Пауза между проходами фонового цикла.</summary>
    public TimeSpan LoopInterval { get; init; } = TimeSpan.FromMinutes(5);
    /// <summary>Интервал опроса простоя во время ожидания.</summary>
    public TimeSpan IdlePollInterval { get; init; } = TimeSpan.FromSeconds(5);
    /// <summary>Тестовый порт контрольного сравнения.</summary>
    public int TestPort { get; init; } = 18132;
}

/// <summary>
/// Координатор автоматического обновления Basalt: проверка стабильных релизов →
/// подготовка совместимого кандидата (закреплённая серия патчей, отдельный каталог
/// сборки) → контрольная проверка на одинаковых входах → применение при выгруженной
/// модели → атомарная фиксация активной версии; при отказе — возврат прежней.
/// Состояние и журнал хранятся локально, прерванные операции восстанавливаются
/// после перезапуска приложения.
/// </summary>
public sealed class AutoUpdater : IDisposable
{
    readonly LauncherDataStore _store;
    readonly BasaltProfile _profile;
    readonly CandidateBuilder _builder;
    readonly IComparisonScenario _verifier;
    readonly IEngineSwitchScenario _switcher;
    readonly IIdleGate _idleGate;
    readonly IEngineProbe _engineProbe;
    readonly UpdateFetch _fetch;
    readonly AutoUpdateOptions _options;

    CancellationTokenSource? _loopCts;
    Task? _loopTask;
    AutoUpdateStatus _status = new()
    {
        Stage = AutoUpdateStage.Idle,
        Headline = "Автообновление выключено",
        Detail = "Включите переключатель «Автоматически обновлять Basalt», чтобы приложение само проверяло стабильные релизы.",
    };

    public event Action<AutoUpdateStatus>? StatusChanged;

    public AutoUpdater(
        LauncherDataStore store,
        BasaltProfile profile,
        CandidateBuilder builder,
        IComparisonScenario verifier,
        IEngineSwitchScenario switcher,
        IIdleGate idleGate,
        IEngineProbe engineProbe,
        UpdateFetch? fetch = null,
        AutoUpdateOptions? options = null)
    {
        _store = store;
        _profile = profile;
        _builder = builder;
        _verifier = verifier;
        _switcher = switcher;
        _idleGate = idleGate;
        _engineProbe = engineProbe;
        _fetch = fetch ?? UpdateChecker.FetchDefault;
        _options = options ?? new AutoUpdateOptions();
    }

    public AutoUpdateStatus Current
    {
        get { lock (_statusLock) return _status; }
    }

    readonly object _statusLock = new();

    public bool IsRunning { get; private set; }

    // ------------------------------------------------------------------ фоновый цикл

    /// <summary>Запускает фоновый цикл автообновления (включается переключателем).</summary>
    public void StartLoop()
    {
        if (_loopTask is not null) return;
        _loopCts = new CancellationTokenSource();
        var token = _loopCts.Token;
        _loopTask = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await RunPassAsync(token, forceRetry: false).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    SetStatus(AutoUpdateStage.Failed, "Сбой автообновления", null, null, ex.Message);
                }

                try { await Task.Delay(_options.LoopInterval, token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        });
    }

    public void StopLoop() => _loopCts?.Cancel();

    /// <summary>Явный повтор: обработать релиз заново, даже если он уже обработан.</summary>
    public Task<AutoUpdateStatus> RunPassExplicitRetryAsync(CancellationToken ct) => RunPassAsync(ct, forceRetry: true);

    // ------------------------------------------------------------------ один проход

    /// <summary>
    /// Один проход автообновления. Возвращает итоговый статус; при занятости
    /// профиля показывает ожидание и возобновляет этап в простое.
    /// </summary>
    public async Task<AutoUpdateStatus> RunPassAsync(CancellationToken ct, bool forceRetry = false)
    {
        var runId = $"run-{DateTime.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid().ToString("N")[..6]}";
        IsRunning = true;
        try
        {
            return await RunPassCoreAsync(runId, ct, forceRetry).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Отмена: незавершённое применение откатывается, указатель не меняется.
            await CancelCleanupAsync(runId, ct).ConfigureAwait(false);
            var status = SetStatus(AutoUpdateStage.Cancelled, "Автообновление отменено",
                "Операция остановлена пользователем; активная версия не изменилась.", null, null);
            return status;
        }
        finally
        {
            IsRunning = false;
        }
    }

    async Task<AutoUpdateStatus> RunPassCoreAsync(string runId, CancellationToken ct, bool forceRetry)
    {
        var active = _store.LoadActiveVersion();
        var inputsHash = InputsHash(active);

        // 1. Проверка последнего стабильного релиза (закрепление точного коммита).
        SetRunningStatus(AutoUpdateStage.CheckingRelease, "Проверка стабильных релизов Basalt…",
            $"Активная версия: {DescribeVersion(active)}.");
        var release = await FetchLatestReleaseAsync(ct).ConfigureAwait(false);
        if (release.Info is null)
        {
            _store.AppendJournal(runId, "checking", "failed", release.Error);
            return SetStatus(AutoUpdateStage.Failed, "Последний стабильный релиз не удалось проверить",
                null, null, release.Error);
        }

        var info = release.Info;

        // Активная база совпадает с последним стабильным релизом — «Basalt актуален»:
        // ничего не подготавливается и не применяется, указатель не меняется.
        var activeBase = active?.Version?.TrimStart('v');
        if (!string.IsNullOrEmpty(activeBase) &&
            string.Equals(activeBase, info.Tag.TrimStart('v'), StringComparison.OrdinalIgnoreCase))
        {
            _store.AppendJournal(runId, "checking", "up-to-date",
                $"Активная база Basalt {active?.Version} совпадает с последним стабильным релизом {info.Tag}; обновление не требуется.");
            return SetStatus(AutoUpdateStage.Skipped,
                "Basalt актуален",
                $"Активная версия: {DescribeVersion(active)}. Последний стабильный релиз upstream: {info.Tag}" +
                (info.PublishedAtText.Length > 0 ? $" от {info.PublishedAtText}" : "") +
                ". Совпадение активной базы со стабильным релизом — ничего не подготавливается и не применяется.");
        }

        var state = _store.LoadState();
        var last = state.LastProcessedRelease;
        if (!forceRetry && last is not null &&
            string.Equals(last.Tag, info.Tag, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(last.UpstreamRevision, info.Commit, StringComparison.Ordinal) &&
            string.Equals(last.InputsHash, inputsHash, StringComparison.Ordinal))
        {
            _store.AppendJournal(runId, "checking", "skipped",
                $"Релиз {info.Tag} уже обработан ({last.Outcome}).");
            return SetStatus(AutoUpdateStage.Skipped,
                $"Релиз {info.Tag} уже обработан",
                $"Итог предыдущей обработки: {last.Outcome}. Тот же релиз не повторяется, пока входы не изменятся " +
                "или пока явно не запрошен повтор.");
        }

        // 2. Подготовка кандидата: закреплённая серия патчей, отдельный каталог сборки.
        SetRunningStatus(AutoUpdateStage.PreparingCandidate,
            $"Подготовка кандидата для релиза {info.Tag}…",
            $"Закреплённая серия из {PinnedPatchSeries.Patches.Count} патчей Qwen4 Peer SM86; сборка в отдельном каталоге. Ревизия upstream: {CandidateBuilder.Short(info.Commit)}.");
        var build = await _builder.PrepareAsync(info.Tag, info.Commit, ct).ConfigureAwait(false);
        if (!build.Success || build.Manifest is null)
        {
            var code = StageCode(build.BlockingStage);
            RecordProcessed(runId, info, inputsHash, $"failed:{code}", build.Error);
            return SetStatus(AutoUpdateStage.Failed,
                "Обновление заблокировано: активная версия сохранена",
                $"Кандидат не подготовлен. Активная версия: {DescribeVersion(active)}.",
                CandidateBuilder.DescribeBlocking(build.BlockingStage), build.Error);
        }

        var manifest = build.Manifest;

        // 3. Контрольная проверка на одинаковых входах (тестовый порт, измерения).
        SetRunningStatus(AutoUpdateStage.VerifyingCandidate,
            $"Проверка кандидата {manifest.Version} на тестовом порту…",
            "Сравнение с активной версией: TTFT, prefill, decode, RAM, VRAM; холодный длинный запрос, " +
            "повтор с кэшем, Vision, вызов инструмента и результат после него. relaxed_drafting=false.");
        var query = new ControlQueryOptions { WorkingPort = _profile.Port, TestPort = _options.TestPort };
        var comparison = await _verifier.RunAsync(
            new ComparisonRequest(manifest, active, query, _store.ReportsDirectory), ct).ConfigureAwait(false);

        if (comparison is null)
        {
            RecordProcessed(runId, info, inputsHash, "failed:scenario", "Сценарий проверки вернул пустой результат.");
            return SetStatus(AutoUpdateStage.Failed, "Проверка кандидата не выполнена",
                null, "сценарий проверки недоступен", "Сценарий проверки вернул пустой результат.");
        }

        // Сценарий сравнения недоступен или не смог выполнить проверку: кандидат
        // остаётся непроверенным, применение блокируется с конкретной причиной.
        if (comparison.Verdict == "scenario_unavailable")
        {
            RecordProcessed(runId, info, inputsHash, "failed:scenario", comparison.VerdictDetail);
            return SetStatus(AutoUpdateStage.Failed,
                "Проверка кандидата не выполнена: сценарий сравнения недоступен",
                $"Активная версия сохранена: {DescribeVersion(active)}.",
                "сценарий сравнения", comparison.VerdictDetail);
        }

        var reportPath = _store.SaveReport($"comparison-{comparison.VerificationId}", comparison.ToJson());
        var comparisonDetail = (comparison.VerdictDetail ?? "") + $" Отчёт: {reportPath}";

        if (comparison.Verdict is "manual_activation_required" or "failed")
        {
            RecordProcessed(runId, info, inputsHash, "failed:verification", comparisonDetail);
            return SetStatus(AutoUpdateStage.Failed,
                "Кандидат не прошёл проверку — нужна ручная активация",
                comparisonDetail,
                "новая регрессия или сбой корректности",
                string.Join("; ", comparison.NewFailures.Select(f => $"{f.Name}: {f.Detail ?? "сбой"}")));
        }

        // 4. Применение только при выгруженной модели и свободном тестовом порту.
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var idle = await _idleGate.CheckAsync(ct).ConfigureAwait(false);
            if (idle.IsIdle) break;
            SetRunningStatus(AutoUpdateStage.WaitingForIdle,
                "Ожидание простоя перед применением",
                $"Кандидат проверен ({comparison.Verdict}). Этап возобновится, когда профиль освободится.",
                idle.Reason);
            await Task.Delay(_options.IdlePollInterval, ct).ConfigureAwait(false);
        }

        // 5. Применение: переключение движка, проверка контракта, атомарная фиксация.
        var candidateRecord = ToActiveRecord(manifest, build.ManifestPath, active);

        // Обязательные флаги запуска (--resident-experts, --peer-exclusive) должны
        // быть явно переданы в манифест кандидата: без них обновление блокируется
        // с конкретной причиной, активная версия сохраняется.
        var candidateFlags = candidateRecord.EngineFlags ?? ControlQueryDefaults.EngineFlags;
        var missingFlags = ControlQueryDefaults.RequiredPeerFlags
            .Where(f => !candidateFlags.ContainsKey(f)).ToList();
        if (missingFlags.Count > 0)
        {
            RecordProcessed(runId, info, inputsHash, "failed:flags",
                $"в манифесте кандидата нет обязательных флагов: {string.Join(", ", missingFlags)}");
            return SetStatus(AutoUpdateStage.Failed,
                "Манифест кандидата не содержит обязательных флагов запуска",
                $"Активная версия сохранена: {DescribeVersion(active)}.",
                "манифест кандидата",
                $"Отсутствуют флаги: {string.Join(", ", missingFlags)}. Они нужны для измеренного снижения " +
                "расхода RAM и должны передаваться сценарию переключения при запуске движка.");
        }

        SetPending(runId, "applying", "switching", build.ManifestPath, info.Tag);
        SetRunningStatus(AutoUpdateStage.Applying,
            $"Применение кандидата {manifest.Version}…",
            "Переключение рабочего движка на проверенную сборку; старая сборка и веса сохранены.");

        var switchResult = await _switcher.SwitchAsync(
            new EngineSwitchRequest(candidateRecord, active, _profile.Port, "auto-update"), ct).ConfigureAwait(false);

        if (!switchResult.Success)
        {
            await RestorePreviousAsync(active, runId, ct).ConfigureAwait(false);
            SetPending(runId, null, null, null, null);
            RecordProcessed(runId, info, inputsHash, "failed:start", switchResult.Error);
            return SetStatus(AutoUpdateStage.RolledBack,
                "Кандидат не запустился — прежняя версия сохранена",
                $"Активная версия: {DescribeVersion(active)}. Ошибка запуска: {switchResult.Error}",
                "запуск кандидата", switchResult.Error);
        }

        SetPending(runId, "applying", "verify", build.ManifestPath, info.Tag);
        SetRunningStatus(AutoUpdateStage.VerifyingActive,
            "Проверка запущенного кандидата…",
            $"Ожидаются: процесс, модель {ControlQueryDefaults.ModelAlias}, контекст 500 000, Vision, loaded=true, две карты.");
        var probe = await _engineProbe.ProbeAsync(ct).ConfigureAwait(false);

        if (!probe.Success)
        {
            await RestorePreviousAsync(active, runId, ct).ConfigureAwait(false);
            SetPending(runId, null, null, null, null);
            RecordProcessed(runId, info, inputsHash, "failed:contract", probe.Error);
            return SetStatus(AutoUpdateStage.RolledBack,
                "Несовпадение контракта или отказ запуска — возвращена прежняя версия",
                $"Активная версия восстановлена: {DescribeVersion(active)}.",
                "проверка контракта после запуска", probe.Error);
        }

        // 6. Атомарная фиксация активной версии (предыдущая сохраняется для отката).
        _store.SaveActiveAtomic(candidateRecord, active);
        SetPending(runId, null, null, null, null);
        RecordProcessed(runId, info, inputsHash, "applied",
            $"Применена версия {manifest.Version}, сборка {CandidateBuilder.Short(manifest.SourceRevision)}.");
        _store.AppendJournal(runId, "applying", "applied",
            $"Активная версия зафиксирована: {manifest.Version} ({CandidateBuilder.Short(manifest.SourceRevision)}).");

        var speedNote = comparison.SpeedImproved
            ? "Зафиксирован прирост скорости."
            : "Прирост скорости не обязателен и не зафиксирован — исправления и совместимости достаточно.";
        return SetStatus(AutoUpdateStage.Completed,
            $"Обновление применено: Basalt {manifest.Version}",
            $"Сборка {CandidateBuilder.Short(manifest.SourceRevision)}, бинарник {CandidateBuilder.Short(manifest.BinarySha256)}. {speedNote} {comparisonDetail}",
            null, null,
            activeVersion: candidateRecord,
            candidate: manifest,
            comparison: comparison);
    }

    // ------------------------------------------------------------------ откат

    /// <summary>Ручная команда «Откатить»: возврат предыдущей версии с тем же контролем.</summary>
    public async Task<AutoUpdateStatus> RollbackAsync(CancellationToken ct)
    {
        var runId = $"rollback-{DateTime.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid().ToString("N")[..6]}";
        IsRunning = true;
        try
        {
            var idle = await _idleGate.CheckAsync(ct).ConfigureAwait(false);
            if (!idle.IsIdle)
                return SetStatus(AutoUpdateStage.Failed, "Откат невозможен",
                    "Прервите активную работу и повторите: откат требует выгруженной модели и свободного рабочего порта.",
                    null, idle.Reason);

            var pointer = _store.LoadPointer();
            if (pointer?.Active is null || pointer.Previous is null)
                return SetStatus(AutoUpdateStage.Failed, "Откат невозможен",
                    "Нет предыдущей версии для отката: указатель активной версии не содержит пары.", null, null);

            var result = await _switcher.SwitchAsync(
                new EngineSwitchRequest(pointer.Previous, pointer.Active, _profile.Port, "manual-rollback"), ct).ConfigureAwait(false);
            if (!result.Success)
                return SetStatus(AutoUpdateStage.Failed, "Откат не выполнен",
                    $"Активная версия не изменена: {pointer.Active.Version}.", "запуск предыдущей версии", result.Error);

            _store.SwapActiveAndPrevious();
            _store.AppendJournal(runId, "rollback", "ok",
                $"Откат выполнен: активна версия {pointer.Previous.Version}, предыдущей стала {pointer.Active.Version}.");
            return SetStatus(AutoUpdateStage.Completed,
                $"Откат выполнен: Basalt {pointer.Previous.Version}",
                $"Активна прежняя версия {DescribeVersion(pointer.Previous)}; отменённая версия сохранена как предыдущая.",
                null, null);
        }
        catch (OperationCanceledException)
        {
            return SetStatus(AutoUpdateStage.Cancelled, "Откат отменён", null, null, null);
        }
        finally
        {
            IsRunning = false;
        }
    }

    // ------------------------------------------------------------------ восстановление после перезапуска

    /// <summary>
    /// Восстанавливает прерванную операцию после перезапуска приложения:
    /// незавершённое применение либо доводится до атомарной фиксации (если движок
    /// уже проверен), либо откатывается к прежней версии. Подготовка и проверка
    /// ничего не меняли — они просто сбрасываются.
    /// </summary>
    public async Task<AutoUpdateStatus?> RecoverAsync(CancellationToken ct)
    {
        var state = _store.LoadState();
        var pending = state.PendingOperation;
        if (pending is null) return null;

        var runId = pending.RunId;
        var pointer = _store.LoadPointer();
        var active = pointer?.Active;
        _store.AppendJournal(runId, "recovery", "start",
            $"Восстановление прерванной операции: этап {pending.Stage}" +
            (pending.SubStage is null ? "" : $"/{pending.SubStage}") + ".");

        AutoUpdateStatus status;
        if (pending.Stage == "applying" && pending.SubStage == "verify")
        {
            var manifest = ReadManifest(pending.CandidateManifestPath);
            if (manifest is not null && active is not null &&
                string.Equals(active.BinaryPath, manifest.BinaryPath, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(active.BinarySha256, manifest.BinarySha256, StringComparison.OrdinalIgnoreCase))
            {
                // Указатель уже зафиксирован — завершаем без изменений.
                status = SetStatus(AutoUpdateStage.Completed,
                    "Прерванная операция завершена",
                    "Кандидат был зафиксирован до перезапуска; активная версия подтверждена.", null, null);
            }
            else
            {
                var probe = await _engineProbe.ProbeAsync(ct).ConfigureAwait(false);
                if (probe.Success && manifest is not null)
                {
                    var record = ToActiveRecord(manifest, pending.CandidateManifestPath, active);
                    _store.SaveActiveAtomic(record, active);
                    status = SetStatus(AutoUpdateStage.Completed,
                        "Прерванная операция восстановлена",
                        $"Движок уже работал на кандидате {manifest.Version}; фиксация завершена после перезапуска.", null, null);
                }
                else
                {
                    await RestorePreviousAsync(active, runId, ct).ConfigureAwait(false);
                    status = SetStatus(AutoUpdateStage.RolledBack,
                        "Прерванная операция откатана",
                        $"После перезапуска проверка кандидата не подтвердилась; восстановлена версия {DescribeVersion(active)}.",
                        null, probe.Error);
                }
            }
        }
        else if (pending.Stage == "applying")
        {
            // Состояние движка неизвестно: восстанавливаем заведомо прежнюю версию.
            await RestorePreviousAsync(active, runId, ct).ConfigureAwait(false);
            status = SetStatus(AutoUpdateStage.RolledBack,
                "Прерванная операция откатана",
                $"Применение было прервано перезапуском; восстановлена версия {DescribeVersion(active)}.", null, null);
        }
        else
        {
            status = SetStatus(AutoUpdateStage.Recovery,
                "Прерванная подготовка сброшена",
                "Подготовка или проверка ничего не меняли; активная версия не затронута.", null, null);
        }

        SetPending(runId, null, null, null, null);
        _store.AppendJournal(runId, "recovery", "done", status.Headline);
        return status;
    }

    async Task CancelCleanupAsync(string runId, CancellationToken ct)
    {
        var state = _store.LoadState();
        var pending = state.PendingOperation;
        if (pending is { Stage: "applying", SubStage: "switching" })
        {
            // Движок мог быть переключён: восстанавливаем прежнюю версию.
            var pointer = _store.LoadPointer();
            await RestorePreviousAsync(pointer?.Active, runId, CancellationToken.None).ConfigureAwait(false);
        }
        if (pending is not null) SetPending(runId, null, null, null, null);
    }

    // ------------------------------------------------------------------ помошники

    async Task RestorePreviousAsync(ActiveVersionRecord? previous, string runId, CancellationToken ct)
    {
        if (previous is null) return;
        try
        {
            var result = await _switcher.SwitchAsync(
                new EngineSwitchRequest(previous, null, _profile.Port, "restore-after-failure"), ct).ConfigureAwait(false);
            _store.AppendJournal(runId, "rollback", result.Success ? "ok" : "failed",
                result.Success
                    ? $"Прежняя версия {previous.Version} восстановлена."
                    : $"Не удалось восстановить прежнюю версию {previous.Version}: {result.Error}");
        }
        catch (OperationCanceledException)
        {
            _store.AppendJournal(runId, "rollback", "failed", "Восстановление прежней версии отменено.");
        }
        catch (Exception ex)
        {
            _store.AppendJournal(runId, "rollback", "failed", $"Ошибка восстановления: {ex.Message}");
        }
    }

    public async Task<ReleaseFetchResult> FetchLatestReleaseAsync(CancellationToken ct)
    {
        try
        {
            var repo = UpdateChecker.BasaltRepo;
            var uri = new Uri($"https://api.github.com/repos/{repo}/releases/latest");
            var raw = await _fetch(uri, ct).ConfigureAwait(false);
            if (!raw.Succeeded)
                return new ReleaseFetchResult(null,
                    $"GitHub API ({uri.Host}): {DescribeFetch(raw)}.");

            string tag;
            string publishedText = "";
            string htmlUrl = $"https://github.com/{repo}/releases";
            bool prerelease, draft;
            try
            {
                using var doc = JsonDocument.Parse(raw.Body!);
                var root = doc.RootElement;
                tag = GetString(root, "tag_name") ?? "";
                publishedText = UpdateChecker.FormatDateText(GetString(root, "published_at"));
                htmlUrl = GetString(root, "html_url") ?? htmlUrl;
                prerelease = root.ValueKind == JsonValueKind.Object &&
                             root.TryGetProperty("prerelease", out var pre) && pre.ValueKind == JsonValueKind.True;
                draft = root.ValueKind == JsonValueKind.Object &&
                        root.TryGetProperty("draft", out var dr) && dr.ValueKind == JsonValueKind.True;
            }
            catch (JsonException)
            {
                return new ReleaseFetchResult(null, "Ответ GitHub API не разобран: ожидался JSON релиза.");
            }

            if (tag.Length == 0)
                return new ReleaseFetchResult(null, "В ответе GitHub API нет тега релиза (tag_name).");
            if (prerelease || draft)
                return new ReleaseFetchResult(null, $"Релиз {tag} не является стабильным (prerelease/draft); стабильных релизов нет.");

            // Закрепление точного коммита тега.
            var refUri = new Uri($"https://api.github.com/repos/{repo}/git/ref/tags/{Uri.EscapeDataString(tag)}");
            var refRaw = await _fetch(refUri, ct).ConfigureAwait(false);
            if (!refRaw.Succeeded)
                return new ReleaseFetchResult(null,
                    $"Релиз {tag} найден, но точный коммит тега закрепить не удалось: {DescribeFetch(refRaw)}.");

            string? commit = null;
            try
            {
                using var doc = JsonDocument.Parse(refRaw.Body!);
                if (doc.RootElement.TryGetProperty("object", out var obj) &&
                    obj.TryGetProperty("sha", out var shaEl) && shaEl.ValueKind == JsonValueKind.String)
                    commit = shaEl.GetString();
            }
            catch (JsonException) { /* разбираемся ниже */ }

            if (string.IsNullOrEmpty(commit) || commit.Length != 40)
                return new ReleaseFetchResult(null,
                    $"Не удалось определить коммит тега {tag}: ответ не содержит object.sha.");

            return new ReleaseFetchResult(new ReleaseInfo(tag, commit, publishedText, htmlUrl), null);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return new ReleaseFetchResult(null, ex.Message);
        }
    }

    string InputsHash(ActiveVersionRecord? active) =>
        PinnedPatchSeries.InputsHash + "|" + (active?.WeightsSha256 ?? "");

    void RecordProcessed(string runId, ReleaseInfo info, string inputsHash, string outcome, string? detail)
    {
        _store.MutateState(s => s
            .WithLastProcessedRelease(new ProcessedReleaseRecord
            {
                Tag = info.Tag,
                UpstreamRevision = info.Commit,
                InputsHash = inputsHash,
                ProcessedAt = DateTimeOffset.Now,
                Outcome = outcome,
                Detail = detail,
            })
            .WithLastRun(DateTimeOffset.Now));
        _store.AppendJournal(runId, "processing", outcome, detail);
    }

    void SetPending(string runId, string? stage, string? subStage, string? manifestPath, string? tag)
    {
        _store.MutateState(s => s.WithPendingOperation(stage is null
            ? null
            : new PendingOperationRecord
            {
                RunId = runId,
                Stage = stage,
                SubStage = subStage,
                CandidateManifestPath = manifestPath,
                ReleaseTag = tag,
                StartedAt = DateTimeOffset.Now,
            }));
    }

    static CandidateManifest? ReadManifest(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        try { return CandidateManifest.FromJson(File.ReadAllText(path)); }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    ActiveVersionRecord ToActiveRecord(CandidateManifest manifest, string? manifestPath, ActiveVersionRecord? previous) => new()
    {
        Version = manifest.Version,
        UpstreamRevision = manifest.UpstreamRevision,
        BuildRevision = manifest.SourceRevision,
        BinaryPath = manifest.BinaryPath,
        BinarySha256 = manifest.BinarySha256,
        // Обновление движка использует текущие проверенные веса.
        WeightsSha256 = string.IsNullOrEmpty(manifest.WeightsSha256) ? previous?.WeightsSha256 : manifest.WeightsSha256,
        WeightsPath = previous?.WeightsPath,
        PatchIds = manifest.PatchIds,
        VerificationId = manifest.ExperimentId,
        ManifestPath = manifestPath,
        ActivatedAt = DateTimeOffset.Now,
        Activation = "auto_verified",
        EngineFlags = manifest.Profile ?? ControlQueryDefaults.EngineFlags,
    };

    static string DescribeVersion(ActiveVersionRecord? record) => record is null
        ? "не определена"
        : $"Basalt {record.Version}" +
          (record.BuildRevision is null ? "" : $" (сборка {CandidateBuilder.Short(record.BuildRevision)})") +
          (record.VerificationId is null ? ", подтверждение не выполнялось" : $", подтверждение {CandidateBuilder.Short(record.VerificationId)}");

    static string StageCode(BuildBlockingStage stage) => stage switch
    {
        BuildBlockingStage.PatchConflict => "patch_conflict",
        BuildBlockingStage.BuildMissing => "build_missing",
        BuildBlockingStage.ChecksumMismatch => "checksum",
        BuildBlockingStage.ScenarioUnavailable => "scenario",
        BuildBlockingStage.BuildTimeout => "build_timeout",
        _ => "unknown",
    };

    static string DescribeFetch(UpdateFetchResult raw)
    {
        if (raw.StatusCode == 429) return "HTTP 429 — превышен лимит запросов API, повторите позже";
        if (raw.StatusCode == 403) return "HTTP 403 — доступ запрещён или превышен лимит запросов API";
        if (raw.StatusCode == 404) return "HTTP 404 — ресурс не найден";
        if (!string.IsNullOrEmpty(raw.Error)) return raw.Error;
        return $"HTTP {raw.StatusCode}";
    }

    static string? GetString(JsonElement root, string name) =>
        root.ValueKind == JsonValueKind.Object &&
        root.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString()
            : null;

    AutoUpdateStatus SetStatus(AutoUpdateStage stage, string headline, string? detail, string? blockingStage = null,
        string? error = null, string? waitingReason = null, ActiveVersionRecord? activeVersion = null,
        CandidateManifest? candidate = null, ComparisonReport? comparison = null)
    {
        var status = new AutoUpdateStatus
        {
            Stage = stage,
            Headline = headline,
            Detail = detail,
            WaitingReason = waitingReason,
            BlockingStage = blockingStage,
            Error = error,
            ActiveVersion = activeVersion ?? _store.LoadActiveVersion(),
            Candidate = candidate,
            Comparison = comparison,
            IsRunning = IsRunning,
            UpdatedAt = DateTimeOffset.Now,
        };
        lock (_statusLock) _status = status;
        StatusChanged?.Invoke(status);
        return status;
    }

    AutoUpdateStatus SetRunningStatus(AutoUpdateStage stage, string headline, string? detail, string? waitingReason = null)
        => SetStatus(stage, headline, detail, null, null, waitingReason);

    public void Dispose() => StopLoop();
}