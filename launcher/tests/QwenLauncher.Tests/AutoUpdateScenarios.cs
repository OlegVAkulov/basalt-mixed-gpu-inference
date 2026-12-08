using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using QwenLauncher.Core;

namespace QwenLauncher.Tests;

/// <summary>
/// Сценарии автоматического обновления Basalt: заглушки и временные файлы,
/// рабочий порт и активный экземпляр Basalt не трогаются (только чтение статуса
/// в живых проверках отдельно).
/// </summary>
static class AutoUpdateScenarios
{
    const string ModelAlias = "qwen4-35b-a3b-nvfp4-win-500000-peer";
    const string WeightsSha = "bf3508be2b110236fe6142182821ef774a7dce3fa18f0c5dc94cd7c49d2531fb";
    const string ReleasesLatestUrl = "https://api.github.com/repos/jesdga95/basalt/releases/latest";

    static readonly QwenControllerOptions Fast = new()
    {
        RefreshInterval = TimeSpan.FromMilliseconds(200),
        PollInterval = TimeSpan.FromMilliseconds(120),
        HealthTimeout = TimeSpan.FromSeconds(1),
        ColdStartTimeout = TimeSpan.FromSeconds(30),
        LoadTimeout = TimeSpan.FromSeconds(20),
        UnloadTimeout = TimeSpan.FromSeconds(6),
    };

    // ------------------------------------------------------------------ окружение

    sealed class FakeUpdateEnvironment : IDisposable
    {
        public string Root { get; }
        public LauncherDataStore Store { get; }
        public ActiveVersionRecord VersionA { get; }
        public string BinaryA { get; }
        public BasaltProfile Profile { get; }
        public int WorkingPort { get; }
        public int TestPort { get; }

        public StubBuildScenario Build = new();
        public StubComparisonScenario Compare = new();
        public StubSwitchScenario Switch = new();
        public StubIdleGate Idle = new();
        public StubEngineProbe Probe = new();
        public Dictionary<string, (int Status, string Body)> ReleaseResponses { get; }

        public FakeUpdateEnvironment(string releaseTag = "v0.7.2", string releaseCommit = "1111111111111111111111111111111111111111")
        {
            Root = Path.Combine(Path.GetTempPath(), "qwen-auto-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
            Store = new LauncherDataStore(Path.Combine(Root, "data"));

            WorkingPort = FreePort();
            TestPort = FreePort();

            BinaryA = Path.Combine(Root, "bin", "basalt-a.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(BinaryA)!);
            File.WriteAllText(BinaryA, "working-build-A");
            var shaA = Sha256(BinaryA);

            VersionA = new ActiveVersionRecord
            {
                Version = "0.7.1",
                UpstreamRevision = PinnedPatchSeries.BaseRevision,
                BuildRevision = PinnedPatchSeries.HeadCommit,
                BinaryPath = BinaryA,
                BinarySha256 = shaA,
                WeightsSha256 = WeightsSha,
                WeightsPath = Path.Combine(Root, "models", "Qwen4-35B-A3B-NVFP4.basalt"),
                PatchIds = PinnedPatchSeries.PatchIds,
                VerificationId = "20261207t070050z-qwen4-peer-500000-basalt-071-abba",
                ActivatedAt = DateTimeOffset.Now,
                Activation = "owner_manual",
                EngineFlags = ControlQueryDefaults.EngineFlags,
            };
            Store.SaveActiveAtomic(VersionA, null);

            Profile = new BasaltProfile
            {
                BaseUrl = $"http://127.0.0.1:{WorkingPort}",
                Model = ModelAlias,
                MaxContext = 500000,
                HarnessProfile = "тестовый",
                LauncherPath = "",
                LauncherExecutable = "pwsh.exe",
            };

            ReleaseResponses = ReleaseFixtures(releaseTag, releaseCommit);
        }

        public AutoUpdater CreateUpdater(UpdateFetch fetch) => new(
            Store, Profile,
            new CandidateBuilder(Build, Store),
            Compare, Switch, Idle, Probe,
            fetch,
            new AutoUpdateOptions
            {
                LoopInterval = TimeSpan.FromMilliseconds(50),
                IdlePollInterval = TimeSpan.FromMilliseconds(60),
                TestPort = TestPort,
            });

        public static Dictionary<string, (int, string)> ReleaseFixtures(string tag, string commit) => new()
        {
            [ReleasesLatestUrl] = (200,
                $"{{\"tag_name\":\"{tag}\",\"name\":\"Basalt {tag.TrimStart('v')}\"," +
                $"\"html_url\":\"https://github.com/jesdga95/basalt/releases/tag/{tag}\"," +
                $"\"published_at\":\"2026-12-07T00:00:00Z\",\"prerelease\":false,\"draft\":false}}"),
            [$"https://api.github.com/repos/jesdga95/basalt/git/ref/tags/{tag}"] = (200,
                $"{{\"ref\":\"refs/tags/{tag}\",\"object\":{{\"sha\":\"{commit}\",\"type\":\"commit\"}}}}"),
        };

        public static string Sha256(string path)
        {
            using var sha = SHA256.Create();
            using var stream = File.OpenRead(path);
            return Convert.ToHexString(sha.ComputeHash(stream)).ToLowerInvariant();
        }

        public void Dispose()
        {
            try { Directory.Delete(Root, true); } catch { /* уборка не критична */ }
        }
    }

    // ------------------------------------------------------------------ заглушки

    sealed class StubBuildScenario : IEngineBuildScenario
    {
        public BuildBlockingStage Failure = BuildBlockingStage.None;
        public string? WrongBinarySha;
        /// <summary>Подмена профиля манифеста кандидата (по умолчанию — контрольные флаги).</summary>
        public IReadOnlyDictionary<string, string>? ProfileOverride;
        public List<BuildScenarioRequest> Requests { get; } = [];

        public Task<BuildScenarioOutcome> BuildAsync(BuildScenarioRequest request, CancellationToken ct)
        {
            Requests.Add(request);
            if (Failure != BuildBlockingStage.None)
                return Task.FromResult(new BuildScenarioOutcome(false, null, null, null, null,
                    Failure, $"имитация блокирующего этапа: {Failure}", "лог сценария сборки", null, null));

            var binary = Path.Combine(request.BuildDirectory, "basalt-candidate.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(binary)!);
            File.WriteAllText(binary, "candidate-build-" + Guid.NewGuid().ToString("N"));
            var sha = FakeUpdateEnvironment.Sha256(binary);
            return Task.FromResult(new BuildScenarioOutcome(true, binary, WrongBinarySha ?? sha,
                PinnedPatchSeries.HeadCommit, "0.7.2-test", BuildBlockingStage.None, null,
                "patch applied: 4/4", request.WeightsSha256, ProfileOverride ?? ControlQueryDefaults.EngineFlags));
        }
    }

    sealed class StubComparisonScenario : IComparisonScenario
    {
        /// <summary>null — сценарий возвращает отчёт «все проверки пройдены».</summary>
        public ComparisonReport? Result;
        public List<ComparisonRequest> Requests { get; } = [];

        public Task<ComparisonReport?> RunAsync(ComparisonRequest request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(Result ?? MakePassReport(request.Candidate.ExperimentId));
        }

        public static ComparisonReport MakePassReport(string verificationId) =>
            MakeReport(verificationId, ReportKind.Pass, speedImproved: false);

        public static ComparisonReport MakeKnownDefectReport(string verificationId) =>
            MakeReport(verificationId, ReportKind.KnownDefect, speedImproved: false);

        public static ComparisonReport MakeRegressionReport(string verificationId) =>
            MakeReport(verificationId, ReportKind.Regression, speedImproved: false);

        enum ReportKind { Pass, KnownDefect, Regression }

        static ComparisonReport MakeReport(string verificationId, ReportKind kind, bool speedImproved)
        {
            // Известный дефект: строгая проверка строкового аргумента не пройдена в обеих
            // ветках (зафиксировано в ABBA-сравнении исходных версий). Новая регрессия:
            // точный вызов инструмента сломан только у кандидата.
            bool strictFails = kind == ReportKind.KnownDefect;
            bool toolFails = kind == ReportKind.Regression;

            var activeChecks = new List<ComparisonCheck>
            {
                new("dual_gpu_placement", true, false, null),
                new("api_contract", true, false, null),
                new("strict_string_argument", !strictFails, strictFails,
                    strictFails ? "известный дефект обеих версий (ABBA-сравнение)" : null),
                new("tool_call_exact", true, false, null),
                new("tool_result_followup", true, false, null),
                new("vision", true, false, null),
                new("cold_long_request", true, false, null),
                new("cached_repeat", true, false, null),
            };

            var candidateChecks = activeChecks.Select(c => c.Name switch
            {
                "strict_string_argument" => new ComparisonCheck(c.Name, !strictFails, false,
                    strictFails ? "строковый аргумент сокращён до кода" : null),
                "tool_call_exact" => new ComparisonCheck(c.Name, !toolFails, false,
                    toolFails ? "аргумент инструмента не совпал с эталоном" : null),
                _ => c,
            }).ToList();

            var measurements = new Dictionary<string, double?>
            {
                ["ttft_ms"] = 420.0,
                ["prefill_tokens_s"] = 1250.0,
                ["decode_tokens_s"] = speedImproved ? 31.4 : 30.9,
                ["ram_peak_mib"] = 21400.0,
                ["vram_peak_mib_gpu0"] = 14800.0,
                ["vram_peak_mib_gpu1"] = 8500.0,
            };

            var report = new ComparisonReport
            {
                VerificationId = verificationId,
                Candidate = new ArmReport("0.7.2-test", PinnedPatchSeries.HeadCommit, "candidate-sha", candidateChecks, measurements),
                Active = new ArmReport("0.7.1", PinnedPatchSeries.HeadCommit, "active-sha", activeChecks, measurements),
                SpeedImproved = speedImproved,
            };
            ComparisonReport.Classify(report);
            return report;
        }
    }

    sealed class StubSwitchScenario : IEngineSwitchScenario
    {
        public bool FailCandidateStart;
        public int DelayMs;
        public List<EngineSwitchRequest> Calls { get; } = [];

        public async Task<EngineSwitchResult> SwitchAsync(EngineSwitchRequest request, CancellationToken ct)
        {
            Calls.Add(request);
            if (DelayMs > 0 && request.Reason == "auto-update")
                await Task.Delay(DelayMs, ct).ConfigureAwait(false);
            if (FailCandidateStart && request.Reason == "auto-update")
                return new EngineSwitchResult(false, "имитация отказа запуска: порт не освободился", "stderr сценария", null);
            return new EngineSwitchResult(true, null, "engine started", 4242);
        }
    }

    sealed class StubIdleGate : IIdleGate
    {
        public volatile bool Idle = true;
        public string Reason = "модель используется";
        public Task<IdleCheck> CheckAsync(CancellationToken ct) =>
            Task.FromResult(Idle ? new IdleCheck(true, null) : new IdleCheck(false, Reason));
    }

    sealed class StubEngineProbe : IEngineProbe
    {
        public EngineProbeOutcome Outcome = new(true, null, null);
        public int Calls;
        public Task<EngineProbeOutcome> ProbeAsync(CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(Outcome);
        }
    }

    static UpdateFetch FixtureFetch(Dictionary<string, (int Status, string Body)> responses) =>
        (uri, _) =>
        {
            if (responses.TryGetValue(uri.ToString(), out var entry))
                return Task.FromResult(new UpdateFetchResult(entry.Status,
                    entry.Status is >= 200 and < 300 ? entry.Body : null, null,
                    entry.Status is >= 200 and < 300 ? null : $"HTTP {entry.Status}"));
            return Task.FromResult(new UpdateFetchResult(404, null, null, "HTTP 404 — ресурс не найден"));
        };

    static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    static async Task WaitForStageAsync(AutoUpdater updater, AutoUpdateStage stage, int timeoutMs = 8000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (updater.Current.Stage == stage) return;
            await Task.Delay(30);
        }
        throw new Exception($"этап {stage} не достигнут; текущий: {updater.Current.Stage} ({updater.Current.Headline}; {updater.Current.Error})");
    }

    // ------------------------------------------------------------------ 1. успешное автообновление без роста скорости

    public static async Task ScenarioAutoUpdateSuccessNoSpeedGain()
    {
        using var env = new FakeUpdateEnvironment();
        using var updater = env.CreateUpdater(FixtureFetch(env.ReleaseResponses));

        var status = await updater.RunPassAsync(CancellationToken.None);
        Check(status.Stage == AutoUpdateStage.Completed,
            $"ожидался Completed, получено {status.Stage}: {status.Headline} {status.Error}");

        var pointer = env.Store.LoadPointer();
        var active = pointer?.Active;
        Check(active is not null, "указатель должен содержать активную версию");
        Check(active!.Version == "0.7.2-test", $"активная версия кандидата, получено: {active.Version}");
        Check(active.BuildRevision == PinnedPatchSeries.HeadCommit, "ревизия сборки — верхний патч серии");
        Check(pointer!.Previous?.Version == "0.7.1", "предыдущая версия сохранена для отката");
        Check(!string.IsNullOrEmpty(active.VerificationId),
            "идентификатор проверки хранится с хешами");
        Check(active.WeightsSha256 == WeightsSha, "при обновлении движка используются текущие проверенные веса");
        Check(active.PatchIds.Count == 4, "манифест содержит идентификаторы четырёх патчей");

        Check(env.Switch.Calls.Count == 1, $"ожидался один вызов переключения, получено {env.Switch.Calls.Count}");
        Check(env.Switch.Calls[0].Target.BinaryPath.EndsWith("basalt-candidate.exe", StringComparison.Ordinal),
            "переключение запустить должно бинарник кандидата");

        Check(env.Compare.Requests.Count == 1, "контрольная проверка выполнена один раз");
        var comparison = env.Compare.Requests[0];
        Check(comparison.Query.RelaxedDrafting == false, "контрольные запросы: relaxed_drafting=false");
        Check(comparison.Query.TestPort == env.TestPort, $"тестовый порт {env.TestPort}");

        var reports = Directory.GetFiles(env.Store.ReportsDirectory, "comparison-*.json");
        Check(reports.Length == 1, $"отчёт сравнения должен сохраняться, найдено {reports.Length}");
        var reportJson = File.ReadAllText(reports[0]);
        Check(reportJson.Contains("ttft_ms") && reportJson.Contains("decode_tokens_s") &&
              reportJson.Contains("ram_peak_mib") && reportJson.Contains("vram_peak_mib_gpu0"),
            "отчёт содержит TTFT, prefill, decode, RAM и VRAM");
        Check(reportJson.Contains("\"verdict\": \"ok\"") || reportJson.Contains("\"verdict\":\"ok\""),
            $"вердикт ok без роста скорости: {reportJson[..Math.Min(200, reportJson.Length)]}");

        var journal = env.Store.ReadJournal();
        Check(journal.Any(j => j.Status == "applied"), "журнал содержит факт применения");

        var state = env.Store.LoadState();
        Check(state.LastProcessedRelease?.Outcome == "applied", "состояние: релиз обработан успешно");
        Check(state.PendingOperation is null, "прерванных операций не осталось");
    }

    // ------------------------------------------------------------------ 2. занятой профиль: ожидание и повтор в простое

    public static async Task ScenarioAutoUpdateBusyProfileWaitAndResume()
    {
        using var env = new FakeUpdateEnvironment();
        env.Idle.Idle = false; // модель используется
        env.Idle.Reason = "модель используется: loaded=true";
        using var updater = env.CreateUpdater(FixtureFetch(env.ReleaseResponses));

        var passTask = updater.RunPassAsync(CancellationToken.None);

        await WaitForStageAsync(updater, AutoUpdateStage.WaitingForIdle);
        Check(updater.Current.WaitingReason?.Contains("модель используется") == true,
            $"статус ожидания должен объяснять причину: {updater.Current.WaitingReason}");

        // Пока профиль занят — применение не выполняется.
        Check(env.Switch.Calls.Count == 0, "при занятом профиле переключение не выполняется");
        Check(env.Store.LoadPointer().Active?.Version == "0.7.1", "активная версия не изменилась в ожидании");

        // Простой: этап возобновляется сам.
        env.Idle.Idle = true;
        var status = await passTask;
        Check(status.Stage == AutoUpdateStage.Completed,
            $"после простоя обновление должно примениться, получено {status.Stage}: {status.Error}");
        Check(env.Store.LoadPointer().Active?.Version == "0.7.2-test", "кандидат применён после простоя");
    }

    // ------------------------------------------------------------------ 3. занят тестовый порт

    public static async Task ScenarioAutoUpdateTestPortBusy()
    {
        using var env = new FakeUpdateEnvironment();
        var tcp = new TcpListener(IPAddress.Loopback, env.TestPort);
        tcp.Start(); // тестовый порт занят
        try
        {
            // Ворота: модель выгружена, но тестовый порт занят.
            using var updater = new AutoUpdater(
                env.Store, env.Profile,
                new CandidateBuilder(env.Build, env.Store),
                env.Compare, env.Switch,
                new PortBusyIdleGate(env.TestPort), env.Probe,
                FixtureFetch(env.ReleaseResponses),
                new AutoUpdateOptions { LoopInterval = TimeSpan.FromMilliseconds(50), IdlePollInterval = TimeSpan.FromMilliseconds(60), TestPort = env.TestPort });

            var passTask = updater.RunPassAsync(CancellationToken.None);
            await WaitForStageAsync(updater, AutoUpdateStage.WaitingForIdle);
            Check(updater.Current.WaitingReason?.Contains("тестовый порт") == true,
                $"причина ожидания — занятый тестовый порт: {updater.Current.WaitingReason}");

            tcp.Stop(); // порт освобождён
            var status = await passTask;
            Check(status.Stage == AutoUpdateStage.Completed,
                $"после освобождения порта обновление применится, получено {status.Stage}");
        }
        finally
        {
            try { tcp.Stop(); } catch { }
        }
    }

    sealed class PortBusyIdleGate : IIdleGate
    {
        readonly int _testPort;
        public PortBusyIdleGate(int testPort) => _testPort = testPort;
        public Task<IdleCheck> CheckAsync(CancellationToken ct) =>
            BasaltClient.IsPortListening(_testPort)
                ? Task.FromResult(new IdleCheck(false, $"занят тестовый порт {_testPort}"))
                : Task.FromResult(new IdleCheck(true, null));
    }

    // ------------------------------------------------------------------ 4. один релиз — один раз; явный повтор; изменение входов

    public static async Task ScenarioAutoUpdateSameReleaseOnce()
    {
        using var env = new FakeUpdateEnvironment();
        using var updater = env.CreateUpdater(FixtureFetch(env.ReleaseResponses));

        var first = await updater.RunPassAsync(CancellationToken.None);
        Check(first.Stage == AutoUpdateStage.Completed, $"первый проход должен примениться: {first.Stage}");

        var second = await updater.RunPassAsync(CancellationToken.None);
        Check(second.Stage == AutoUpdateStage.Skipped,
            $"тот же релиз не повторяется, получено {second.Stage}: {second.Headline}");
        Check(env.Switch.Calls.Count == 1, "повторное применение не выполняется");

        // Явный повтор обрабатывает релиз заново.
        var retry = await updater.RunPassExplicitRetryAsync(CancellationToken.None);
        Check(retry.Stage == AutoUpdateStage.Completed,
            $"явный повтор обрабатывает релиз, получено {retry.Stage}");
        Check(env.Switch.Calls.Count == 2, "явный повтор привёл к новому переключению");

        // Изменение входов (веса) снимает дедупликацию.
        var pointer = env.Store.LoadPointer();
        var changedWeights = new ActiveVersionRecord
        {
            Version = pointer!.Active!.Version,
            BuildRevision = pointer.Active.BuildRevision,
            BinaryPath = pointer.Active.BinaryPath,
            BinarySha256 = pointer.Active.BinarySha256,
            WeightsSha256 = "ffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffff",
            PatchIds = pointer.Active.PatchIds,
            VerificationId = pointer.Active.VerificationId,
            ActivatedAt = DateTimeOffset.Now,
            Activation = "auto_verified",
        };
        env.Store.SaveActiveAtomic(changedWeights, pointer.Previous);
        var third = await updater.RunPassAsync(CancellationToken.None);
        Check(third.Stage != AutoUpdateStage.Skipped,
            $"при изменении входов релиз обрабатывается снова, получено {third.Stage}");
    }

    // ------------------------------------------------------------------ 5. известный дефект — не регрессия

    public static async Task ScenarioAutoUpdateKnownDefect()
    {
        using var env = new FakeUpdateEnvironment();
        env.Compare.Result = StubComparisonScenario.MakeKnownDefectReport("test-known-defect");
        using var updater = env.CreateUpdater(FixtureFetch(env.ReleaseResponses));

        var status = await updater.RunPassAsync(CancellationToken.None);
        Check(status.Stage == AutoUpdateStage.Completed,
            $"известный дефект не блокирует применение, получено {status.Stage}: {status.Error}");
        Check(status.Detail?.Contains("известный дефект", StringComparison.OrdinalIgnoreCase) == true ||
              status.Comparison?.VerdictDetail?.Contains("известный дефект") == true,
            $"известный дефект показывается: {status.Detail}");
        Check(env.Store.LoadPointer().Active?.Version == "0.7.2-test", "кандидат применён");
    }

    // ------------------------------------------------------------------ 6. новая регрессия — ручная активация

    public static async Task ScenarioAutoUpdateNewRegression()
    {
        using var env = new FakeUpdateEnvironment();
        env.Compare.Result = StubComparisonScenario.MakeRegressionReport("test-regression");
        using var updater = env.CreateUpdater(FixtureFetch(env.ReleaseResponses));

        var status = await updater.RunPassAsync(CancellationToken.None);
        Check(status.Stage == AutoUpdateStage.Failed,
            $"новая регрессия блокирует автоприменение, получено {status.Stage}");
        Check(status.Error?.Contains("tool_call_exact") == true,
            $"показывается конкретное исключение: {status.Error}");
        Check(status.Headline.Contains("ручная активация", StringComparison.OrdinalIgnoreCase),
            $"заголовок сообщает о ручной активации: {status.Headline}");
        Check(env.Store.LoadPointer().Active?.Version == "0.7.1", "активная версия сохранена");
        Check(env.Switch.Calls.Count == 0, "при регрессии переключение не выполняется");
        Check(env.Store.LoadState().LastProcessedRelease?.Outcome == "failed:verification",
            "итог обработки записан в состояние");
    }

    // ------------------------------------------------------------------ 7. конфликт патчей

    public static async Task ScenarioAutoUpdatePatchConflict()
    {
        using var env = new FakeUpdateEnvironment();
        env.Build.Failure = BuildBlockingStage.PatchConflict;
        using var updater = env.CreateUpdater(FixtureFetch(env.ReleaseResponses));

        var status = await updater.RunPassAsync(CancellationToken.None);
        Check(status.Stage == AutoUpdateStage.Failed, $"ожидался Failed, получено {status.Stage}");
        Check(status.BlockingStage?.Contains("конфликт патчей") == true,
            $"блокирующий этап — конфликт патчей: {status.BlockingStage}");
        Check(env.Store.LoadPointer().Active?.Version == "0.7.1", "активная версия сохранена");
        Check(env.Switch.Calls.Count == 0, "при конфликте патчей переключение не выполняется");
        Check(env.Store.LoadState().LastProcessedRelease?.Outcome == "failed:patch_conflict",
            "итог: failed:patch_conflict");
    }

    // ------------------------------------------------------------------ 8. ошибка SHA-256

    public static async Task ScenarioAutoUpdateChecksumMismatch()
    {
        using var env = new FakeUpdateEnvironment();
        env.Build.WrongBinarySha = new string('d', 64); // заявленный хеш не совпадает с фактическим
        using var updater = env.CreateUpdater(FixtureFetch(env.ReleaseResponses));

        var status = await updater.RunPassAsync(CancellationToken.None);
        Check(status.Stage == AutoUpdateStage.Failed, $"ожидался Failed, получено {status.Stage}");
        Check(status.BlockingStage?.Contains("контрольной суммы") == true,
            $"блокирующий этап — контрольная сумма: {status.BlockingStage}");
        Check(status.Error?.Contains("ожидалось") == true,
            $"ошибка показывает ожидалось/фактически: {status.Error}");
        Check(env.Store.LoadPointer().Active?.Version == "0.7.1", "активная версия сохранена");
        Check(env.Store.LoadState().LastProcessedRelease?.Outcome == "failed:checksum",
            "итог: failed:checksum");
    }

    // ------------------------------------------------------------------ 9. отмена

    public static async Task ScenarioAutoUpdateCancel()
    {
        using var env = new FakeUpdateEnvironment();
        env.Idle.Idle = false;
        using var updater = env.CreateUpdater(FixtureFetch(env.ReleaseResponses));

        using var cts = new CancellationTokenSource();
        var passTask = updater.RunPassAsync(cts.Token);
        await WaitForStageAsync(updater, AutoUpdateStage.WaitingForIdle);
        cts.Cancel();

        var status = await passTask;
        Check(status.Stage == AutoUpdateStage.Cancelled, $"ожидался Cancelled, получено {status.Stage}");
        Check(env.Store.LoadPointer().Active?.Version == "0.7.1", "при отмене активная версия не меняется");
        Check(env.Store.LoadState().PendingOperation is null, "прерванных операций не осталось");
    }

    public static async Task ScenarioAutoUpdateCancelDuringApply()
    {
        using var env = new FakeUpdateEnvironment();
        env.Switch.DelayMs = 3000; // переключение затянулось
        using var updater = env.CreateUpdater(FixtureFetch(env.ReleaseResponses));

        using var cts = new CancellationTokenSource();
        var passTask = updater.RunPassAsync(cts.Token);
        await Task.Delay(300); // даём дойти до этапа применения
        cts.Cancel();

        var status = await passTask;
        Check(status.Stage == AutoUpdateStage.Cancelled, $"ожидался Cancelled, получено {status.Stage}");
        Check(env.Switch.Calls.Any(c => c.Reason == "restore-after-failure"),
            "при отмене применения прежняя версия восстанавливается");
        Check(env.Store.LoadPointer().Active?.Version == "0.7.1", "активная версия не изменилась");
        Check(env.Store.LoadState().PendingOperation is null, "прерванная операция очищена");
    }

    // ------------------------------------------------------------------ 10. перезапуск: восстановление прерванной операции

    public static async Task ScenarioAutoUpdateRestartRecovery()
    {
        // Вариант 1: применение прервано на переключении — состояние движка неизвестно,
        // восстановление возвращает прежнюю версию.
        using (var env = new FakeUpdateEnvironment())
        {
            var manifestPath = CreateCandidateManifestFile(env);
            env.Store.MutateState(s => s.WithPendingOperation(new PendingOperationRecord
            {
                RunId = "interrupted-run",
                Stage = "applying",
                SubStage = "switching",
                CandidateManifestPath = manifestPath,
                ReleaseTag = "v0.7.2",
                StartedAt = DateTimeOffset.Now,
            }));

            using var updater = env.CreateUpdater(FixtureFetch(env.ReleaseResponses)); // «новый запуск приложения»
            var status = await updater.RecoverAsync(CancellationToken.None);
            Check(status is not null, "прерванная операция должна восстанавливаться");
            Check(status!.Stage == AutoUpdateStage.RolledBack, $"ожидался RolledBack, получено {status.Stage}");
            Check(env.Switch.Calls.Any(c => c.Target.Version == "0.7.1" && c.Reason == "restore-after-failure"),
                "восстановление запускает прежнюю версию");
            Check(env.Store.LoadState().PendingOperation is null, "после восстановления операций нет");
            Check(env.Store.ReadJournal().Any(j => j.Stage == "recovery"), "журнал содержит восстановление");
        }

        // Вариант 2: движок уже проверен, фиксация не завершена — восстановление фиксирует кандидата.
        using (var env = new FakeUpdateEnvironment())
        {
            var manifestPath = CreateCandidateManifestFile(env);
            env.Store.MutateState(s => s.WithPendingOperation(new PendingOperationRecord
            {
                RunId = "interrupted-run-2",
                Stage = "applying",
                SubStage = "verify",
                CandidateManifestPath = manifestPath,
                ReleaseTag = "v0.7.2",
                StartedAt = DateTimeOffset.Now,
            }));

            using var updater = env.CreateUpdater(FixtureFetch(env.ReleaseResponses));
            var status = await updater.RecoverAsync(CancellationToken.None);
            Check(status?.Stage == AutoUpdateStage.Completed, $"ожидался Completed, получено {status?.Stage}");
            var active = env.Store.LoadPointer().Active;
            Check(active?.Version == "0.7.2-test", $"кандидат зафиксирован после перезапуска: {active?.Version}");
        }

        // Вариант 3: проверка кандидата не подтвердилась после перезапуска — откат.
        using (var env = new FakeUpdateEnvironment())
        {
            var manifestPath = CreateCandidateManifestFile(env);
            env.Probe.Outcome = new EngineProbeOutcome(false, "контракт не подтвердился", null);
            env.Store.MutateState(s => s.WithPendingOperation(new PendingOperationRecord
            {
                RunId = "interrupted-run-3",
                Stage = "applying",
                SubStage = "verify",
                CandidateManifestPath = manifestPath,
                ReleaseTag = "v0.7.2",
                StartedAt = DateTimeOffset.Now,
            }));

            using var updater = env.CreateUpdater(FixtureFetch(env.ReleaseResponses));
            var status = await updater.RecoverAsync(CancellationToken.None);
            Check(status?.Stage == AutoUpdateStage.RolledBack, $"ожидался RolledBack, получено {status?.Stage}");
            Check(env.Store.LoadPointer().Active?.Version == "0.7.1", "прежняя версия восстановлена");
        }

        // Без прерванной операции восстановление ничего не делает.
        using (var env = new FakeUpdateEnvironment())
        {
            using var updater = env.CreateUpdater(FixtureFetch(env.ReleaseResponses));
            var status = await updater.RecoverAsync(CancellationToken.None);
            Check(status is null, "без прерванной операции восстановление не требуется");
        }
    }

    static string CreateCandidateManifestFile(FakeUpdateEnvironment env)
    {
        var manifest = new CandidateManifest
        {
            Version = "0.7.2-test",
            ApprovedForActivation = false,
            ExperimentId = "test-candidate-b",
            UpstreamRevision = PinnedPatchSeries.BaseRevision,
            SourceRevision = PinnedPatchSeries.HeadCommit,
            BinaryPath = Path.Combine(env.Root, "bin", "basalt-b.exe"),
            BinarySha256 = FakeUpdateEnvironment.Sha256(BinaryBPath(env)),
            WeightsSha256 = WeightsSha,
            PatchIds = PinnedPatchSeries.PatchIds,
        };
        return env.Store.SaveCandidateManifest(manifest);
    }

    static string BinaryBPath(FakeUpdateEnvironment env)
    {
        var path = Path.Combine(env.Root, "bin", "basalt-b.exe");
        if (!File.Exists(path))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "candidate-build-B");
        }
        return path;
    }

    // ------------------------------------------------------------------ 11. ошибка запуска кандидата — откат

    public static async Task ScenarioAutoUpdateStartFailureRollback()
    {
        using var env = new FakeUpdateEnvironment();
        env.Switch.FailCandidateStart = true;
        using var updater = env.CreateUpdater(FixtureFetch(env.ReleaseResponses));

        var status = await updater.RunPassAsync(CancellationToken.None);
        Check(status.Stage == AutoUpdateStage.RolledBack, $"ожидался RolledBack, получено {status.Stage}: {status.Headline}");
        Check(status.Error?.Contains("имитация отказа запуска") == true, $"конкретная ошибка запуска: {status.Error}");
        Check(env.Switch.Calls.Count == 2 && env.Switch.Calls[1].Reason == "restore-after-failure",
            "после отказа запуска прежняя версия восстанавливается");
        Check(env.Switch.Calls[1].Target.Version == "0.7.1", "восстанавливается именно прежняя версия");
        Check(env.Store.LoadPointer().Active?.Version == "0.7.1", "активная версия не изменилась");
        Check(env.Store.LoadState().LastProcessedRelease?.Outcome == "failed:start", "итог: failed:start");
    }

    // ------------------------------------------------------------------ 12. несовпадение контракта после запуска — откат

    public static async Task ScenarioAutoUpdateContractMismatchRollback()
    {
        using var env = new FakeUpdateEnvironment();
        env.Probe.Outcome = new EngineProbeOutcome(false,
            "Модель отвечает, но параметры не соответствуют контракту: контекст 262 144 вместо 500 000 (порт 18131).", null);
        using var updater = env.CreateUpdater(FixtureFetch(env.ReleaseResponses));

        var status = await updater.RunPassAsync(CancellationToken.None);
        Check(status.Stage == AutoUpdateStage.RolledBack, $"ожидался RolledBack, получено {status.Stage}");
        Check(status.Error?.Contains("контракт", StringComparison.OrdinalIgnoreCase) == true,
            $"показывается причина несовпадения контракта: {status.Error}");
        Check(env.Switch.Calls.Any(c => c.Reason == "restore-after-failure"), "прежняя версия восстановлена");
        Check(env.Store.LoadPointer().Active?.Version == "0.7.1", "активная версия прежняя");
        Check(env.Store.LoadState().LastProcessedRelease?.Outcome == "failed:contract", "итог: failed:contract");
    }

    // ------------------------------------------------------------------ 13. ручная команда «Откатить»

    public static async Task ScenarioManualRollback()
    {
        using var env = new FakeUpdateEnvironment();
        using var updater = env.CreateUpdater(FixtureFetch(env.ReleaseResponses));

        var applied = await updater.RunPassAsync(CancellationToken.None);
        Check(applied.Stage == AutoUpdateStage.Completed, $"подготовка к откату: {applied.Stage}");

        // Откат при занятом профиле невозможен.
        env.Idle.Idle = false;
        var blocked = await updater.RollbackAsync(CancellationToken.None);
        Check(blocked.Stage == AutoUpdateStage.Failed && blocked.Headline.Contains("невозможен"),
            $"откат при занятом профиле блокируется: {blocked.Headline}");

        env.Idle.Idle = true;
        var rollback = await updater.RollbackAsync(CancellationToken.None);
        Check(rollback.Stage == AutoUpdateStage.Completed, $"откат выполнен, получено {rollback.Stage}: {rollback.Error}");
        var pointer = env.Store.LoadPointer();
        Check(pointer?.Active?.Version == "0.7.1", $"активна прежняя версия: {pointer?.Active?.Version}");
        Check(pointer?.Previous?.Version == "0.7.2-test", "отменённая версия сохранена как предыдущая");
        Check(env.Switch.Calls.Any(c => c.Reason == "manual-rollback" && c.Target.Version == "0.7.1"),
            "откат запускает прежнюю сборку");
        Check(env.Store.ReadJournal().Any(j => j.Stage == "rollback" && j.Status == "ok"),
            "журнал содержит откат");
    }

    // ------------------------------------------------------------------ 14. холодный старт через обновлённый профиль

    public static async Task ScenarioColdStartUpdatedProfile()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "qwen-launcher-tests", "cold-updated-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var port = FreePort();
            var asset = Path.Combine(AppContext.BaseDirectory, "assets", "Start-Stub-Qwen4.ps1");
            Check(File.Exists(asset), $"ассет заглушки не найден: {asset}");
            var scriptPath = Path.Combine(tempDir, "Start-Stub-Qwen4.ps1");
            File.Copy(asset, scriptPath, overwrite: true);
            var argsFile = Path.Combine(tempDir, "received-args.txt");
            if (File.Exists(argsFile)) File.Delete(argsFile);

            // «Обновлённый профиль»: файл настроек указывает на скрипт запуска обновлённой сборки.
            var profilePath = Path.Combine(tempDir, BasaltProfile.FileName);
            var expectedArgs = new[]
            {
                "-Peer", "-PeerCompactCandidate", "-Context", "500000",
                "-Port", port.ToString(), "-PeerExpertCache", "4600", "-Drafter", "mtp",
            };
            File.WriteAllText(profilePath,
                $"{{\"baseUrl\":\"http://127.0.0.1:{port}\",\"model\":\"{ModelAlias}\"," +
                $"\"maxContext\":500000,\"harnessProfile\":\"тестовый\"," +
                $"\"launcherPath\":\"{scriptPath.Replace('\\', '/')}\"," +
                $"\"launcherArgs\":[{string.Join(",", expectedArgs.Select(a => $"\"{a}\""))}]," +
                $"\"launcherExecutable\":\"pwsh.exe\"}}");

            var profile = BasaltProfile.Load(profilePath);
            Check(profile.ProfileDirectory == Path.GetFullPath(tempDir), "каталог профиля определён");
            Check(LauncherDataStore.ResolveDefaultDirectory(profile) ==
                  Path.Combine(Path.GetFullPath(tempDir), "qwen-launcher-data"),
                "каталог данных по умолчанию — рядом с профилем");

            using var controller = new QwenController(profile, new BasaltClient(profile), Fast);
            var ran = await controller.StartAsync();
            Check(ran, "операция должна была выполниться");
            Check(controller.Current.Phase == LauncherPhase.Ready,
                $"ожидалась Ready после холодного старта через обновлённый профиль, получено {controller.Current.Phase}: {controller.Current.ErrorReason}");
            Check(File.Exists(argsFile), "скрипт запуска выполнился");
            Check(File.ReadAllText(argsFile).Trim() == string.Join("|", expectedArgs),
                "аргументы обновлённого профиля переданы как есть");

            try { controller.LauncherProcess?.Kill(entireProcessTree: true); } catch { }
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    // ------------------------------------------------------------------ 15. переключение между двумя тестовыми версиями

    public static async Task ScenarioSwitchBetweenTwoVersions()
    {
        using var env = new FakeUpdateEnvironment();
        using var updater = env.CreateUpdater(FixtureFetch(env.ReleaseResponses));

        // A → B (автообновление).
        var first = await updater.RunPassAsync(CancellationToken.None);
        Check(first.Stage == AutoUpdateStage.Completed, $"A→B: {first.Stage}");
        Check(env.Store.LoadPointer().Active?.Version == "0.7.2-test", "активна версия B");

        // B → A (ручной откат).
        var rollback = await updater.RollbackAsync(CancellationToken.None);
        Check(rollback.Stage == AutoUpdateStage.Completed, $"B→A: {rollback.Stage}");
        Check(env.Store.LoadPointer().Active?.Version == "0.7.1", "активна версия A");
        Check(env.Store.LoadPointer().Active!.BinaryPath == env.BinaryA, "запускается бинарник прежней сборки");

        // A → B (явный повтор автообновления).
        var second = await updater.RunPassExplicitRetryAsync(CancellationToken.None);
        Check(second.Stage == AutoUpdateStage.Completed, $"A→B повторно: {second.Stage}");
        var pointer = env.Store.LoadPointer();
        Check(pointer.Active?.Version == "0.7.2-test", "снова активна версия B");
        Check(pointer.Previous?.Version == "0.7.1", "предыдущая версия сохранена после повторного применения");

        var switchBinaries = env.Switch.Calls.Select(c => c.Target.BinaryPath).ToList();
        Check(switchBinaries.Count == 3, $"три переключения: {switchBinaries.Count}");
        Check(switchBinaries[0].EndsWith("basalt-candidate.exe", StringComparison.Ordinal), "1: кандидат");
        Check(switchBinaries[1] == env.BinaryA, "2: откат на прежнюю сборку");
        Check(switchBinaries[2].EndsWith("basalt-candidate.exe", StringComparison.Ordinal), "3: повторный кандидат");
    }

    // ------------------------------------------------------------------ 16. версия из манифеста запущенного бинарника

    public static async Task ScenarioVersionFromManifest()
    {
        var profile = new BasaltProfile
        {
            BaseUrl = "http://127.0.0.1:1",
            Model = ModelAlias,
            MaxContext = 500000,
            HarnessProfile = "тестовый",
            LauncherPath = "",
            LauncherExecutable = "pwsh.exe",
        };

        var active = new ActiveVersionRecord
        {
            Version = "0.7.1",
            UpstreamRevision = PinnedPatchSeries.BaseRevision,
            BuildRevision = "c52a2e0dceb880f253afda933092351ff69b75ad",
            BinaryPath = "fixture/basalt.exe",
            BinarySha256 = "74a08c45929c599dc6ed8987b19ddec3ade669256b847e2a03ed3f37d31f6758",
            WeightsSha256 = WeightsSha,
            PatchIds = PinnedPatchSeries.PatchIds,
            VerificationId = "20261207t070050z-qwen4-peer-500000-basalt-071-abba",
            Activation = "owner_manual",
        };

        // Новый стабильный релиз — внимание, фактическая версия из манифеста.
        using var checker = new UpdateChecker(profile, FixtureFetch(new Dictionary<string, (int, string)>
        {
            [ReleasesLatestUrl] = (200,
                "{\"tag_name\":\"v0.7.2\",\"html_url\":\"https://github.com/jesdga95/basalt/releases/tag/v0.7.2\"," +
                "\"published_at\":\"2026-12-07T00:00:00Z\",\"prerelease\":false,\"draft\":false}"),
        }), activeVersion: active);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var item = await checker.CheckBasaltAsync(cts.Token);
        Check(item.State == UpdateItemState.Attention, $"ожидалось внимание, получено {item.State}");
        Check(item.Headline.Contains("v0.7.2"), $"в заголовке тег релиза: {item.Headline}");
        Check(item.Detail?.Contains("Basalt 0.7.1") == true, $"фактическая версия из манифеста: {item.Detail}");
        Check(item.Detail?.Contains("c52a2e0dceb8") == true, $"ревизия сборки из манифеста: {item.Detail}");
        Check(item.Detail?.Contains("74a08c45929c") == true, $"SHA-256 бинарника из манифеста: {item.Detail}");
        Check(item.Detail?.Contains("20261207t070") == true, $"идентификатор проверки: {item.Detail}");
        Check(item.Detail?.Contains("SM86 Peer") == true, $"предупреждение о совместимости: {item.Detail}");

        // База совпадает с релизом — актуально.
        using var checker2 = new UpdateChecker(profile, FixtureFetch(new Dictionary<string, (int, string)>
        {
            [ReleasesLatestUrl] = (200,
                "{\"tag_name\":\"v0.7.1\",\"html_url\":\"https://github.com/jesdga95/basalt/releases/tag/v0.7.1\"," +
                "\"published_at\":\"2026-12-07T00:00:00Z\",\"prerelease\":false,\"draft\":false}"),
        }), activeVersion: active);
        var item2 = await checker2.CheckBasaltAsync(cts.Token);
        Check(item2.State == UpdateItemState.Ok, $"ожидался ok, получено {item2.State}: {item2.Headline}");

        // Без манифеста — честное сообщение, догадок по папкам нет.
        using var checker3 = new UpdateChecker(profile, FixtureFetch(new Dictionary<string, (int, string)>
        {
            [ReleasesLatestUrl] = (200,
                "{\"tag_name\":\"v0.7.2\",\"html_url\":\"https://github.com/jesdga95/basalt/releases/tag/v0.7.2\"," +
                "\"published_at\":\"2026-12-07T00:00:00Z\"}"),
        }));
        var item3 = await checker3.CheckBasaltAsync(cts.Token);
        Check(item3.State == UpdateItemState.Attention, $"ожидалось внимание, получено {item3.State}");
        Check(item3.Detail?.Contains("манифест") == true,
            $"без манифеста сообщается прямо: {item3.Detail}");
    }

    // ------------------------------------------------------------------ 17. сценарий недоступен

    public static async Task ScenarioAutoUpdateScenarioUnavailable()
    {
        using var env = new FakeUpdateEnvironment();
        using var updater = new AutoUpdater(
            env.Store, env.Profile,
            new CandidateBuilder(new ScriptEngineBuildScenario(null), env.Store), // сценарий не настроен
            new ScriptComparisonScenario(null),
            new ScriptEngineSwitchScenario(null),
            env.Idle, env.Probe,
            FixtureFetch(env.ReleaseResponses),
            new AutoUpdateOptions { IdlePollInterval = TimeSpan.FromMilliseconds(60) });

        var status = await updater.RunPassAsync(CancellationToken.None);
        Check(status.Stage == AutoUpdateStage.Failed, $"ожидался Failed, получено {status.Stage}");
        Check(status.BlockingStage?.Contains("сценарий", StringComparison.OrdinalIgnoreCase) == true,
            $"блокирующий этап — недоступный сценарий: {status.BlockingStage}");
        Check(env.Store.LoadPointer().Active?.Version == "0.7.1", "активная версия сохранена");
    }

    // ------------------------------------------------------------------ 18. состояние и журнал хранятся локально

    public static async Task ScenarioStateAndJournalPersisted()
    {
        using var env = new FakeUpdateEnvironment();
        using (var updater = env.CreateUpdater(FixtureFetch(env.ReleaseResponses)))
        {
            await updater.RunPassAsync(CancellationToken.None);
        }

        // «Перезапуск»: файлы на диске переживают создание нового экземпляра.
        Check(File.Exists(env.Store.ActiveVersionPath), "указатель активной версии сохранён локально");
        Check(File.Exists(env.Store.StatePath), "состояние автообновления сохранено локально");
        Check(File.Exists(env.Store.JournalPath), "журнал сохранён локально");

        var reopened = new LauncherDataStore(env.Store.Directory);
        var pointer = reopened.LoadPointer();
        Check(pointer?.Active?.Version == "0.7.2-test", "указатель читается после перезапуска");
        Check(pointer?.Previous?.Version == "0.7.1", "предыдущая версия читается после перезапуска");
        var state = reopened.LoadState();
        Check(state.LastProcessedRelease?.Tag == "v0.7.2", "состояние читается после перезапуска");
        Check(reopened.ReadJournal().Count >= 3, "журнал содержит записи после перезапуска");

        var stateJson = File.ReadAllText(env.Store.StatePath);
        Check(stateJson.Contains("v0.7.2"), "состояние содержит обработанный релиз");
    }

    // ------------------------------------------------------------------ 19. кнопка «Обновить Basalt»: активная база совпадает с релизом

    public static async Task ScenarioUpdateButtonUpToDate()
    {
        // Активная версия 0.7.1, последний стабильный релиз v0.7.1 — «Basalt актуален»:
        // ничего не подготавливается и не применяется, указатель не меняется.
        using var env = new FakeUpdateEnvironment("v0.7.1", "8a33eaeaa1d5d9f6dfc299891c2e422ca084fbb2");
        using var updater = env.CreateUpdater(FixtureFetch(env.ReleaseResponses));

        var status = await updater.RunPassAsync(CancellationToken.None);
        Check(status.Stage == AutoUpdateStage.Skipped,
            $"ожидался Skipped с итогом «Basalt актуален», получено {status.Stage}: {status.Headline}");
        Check(status.Headline == "Basalt актуален",
            $"заголовок должен быть «Basalt актуален», получено: {status.Headline}");
        Check(status.Detail?.Contains("v0.7.1") == true,
            $"в подробностях должен быть тег релиза: {status.Detail}");
        Check(env.Build.Requests.Count == 0, "при актуальной базе сборка кандидата не запускается");
        Check(env.Compare.Requests.Count == 0, "при актуальной базе сравнение не запускается");
        Check(env.Switch.Calls.Count == 0, "при актуальной базе переключение не выполняется");
        Check(env.Store.LoadPointer().Active?.Version == "0.7.1", "активная версия не изменилась");
        Check(env.Store.LoadState().LastProcessedRelease is null,
            "итог «актуален» не записывается как обработанный релиз");
        Check(env.Store.ReadJournal().Any(j => j.Status == "up-to-date"),
            "журнал содержит факт совпадения активной базы с релизом");
        Check(!updater.IsRunning, "после команды кнопка снова доступна (операция завершена)");
    }

    // ------------------------------------------------------------------ 20. кнопка «Обновить Basalt»: обновление недоступно — конкретная причина

    public static async Task ScenarioUpdateButtonUnavailableReason()
    {
        using var env = new FakeUpdateEnvironment();
        using var updater = env.CreateUpdater(ErrorFetch("соединение с api.github.com не установлено"));

        var status = await updater.RunPassAsync(CancellationToken.None);
        Check(status.Stage == AutoUpdateStage.Failed, $"ожидался Failed, получено {status.Stage}");
        Check(status.Error?.Contains("GitHub API") == true,
            $"причина должна называть источник: {status.Error}");
        Check(status.Error?.Contains("соединение") == true,
            $"причина должна быть конкретной: {status.Error}");
        Check(env.Store.LoadPointer().Active?.Version == "0.7.1", "активная версия сохранена");
        Check(env.Switch.Calls.Count == 0, "при недоступном обновлении переключение не выполняется");
        Check(!updater.IsRunning, "после отказа кнопка «Обновить Basalt» снова доступна");
    }

    static UpdateFetch ErrorFetch(string error) =>
        (_, _) => Task.FromResult(new UpdateFetchResult(0, null, null, error));

    // ------------------------------------------------------------------ 21. обязательные флаги кандидата (--resident-experts, --peer-exclusive)

    public static async Task ScenarioUpdateButtonMissingPeerFlags()
    {
        // Кандидат, в манифесте которого нет обязательных флагов RAM-режима,
        // блокируется с конкретной причиной; активная версия сохраняется.
        using var env = new FakeUpdateEnvironment();
        env.Build.ProfileOverride = new Dictionary<string, string>
        {
            ["--alias"] = ModelAlias,
            ["--max-context"] = "500000",
            // намеренно без --resident-experts и --peer-exclusive
        };
        using var updater = env.CreateUpdater(FixtureFetch(env.ReleaseResponses));

        var status = await updater.RunPassAsync(CancellationToken.None);
        Check(status.Stage == AutoUpdateStage.Failed, $"ожидался Failed, получено {status.Stage}");
        Check(status.Error?.Contains("--peer-exclusive") == true,
            $"причина должна называть отсутствующий флаг: {status.Error}");
        Check(status.Error?.Contains("--resident-experts") == true,
            $"причина должна называть оба обязательных флага: {status.Error}");
        Check(env.Switch.Calls.Count == 0, "кандидат без обязательных флагов не переключается");
        Check(env.Store.LoadPointer().Active?.Version == "0.7.1", "активная версия сохранена");
        Check(env.Store.LoadState().LastProcessedRelease?.Outcome == "failed:flags",
            "итог обработки: failed:flags");
    }

    public static async Task ScenarioPeerExclusiveFlags()
    {
        // Флаги RAM-режима входят в контрольные параметры и передаются сценарию
        // переключения как аргументы без значения; манифест кандидата их сохраняет.
        Check(ControlQueryDefaults.EngineFlags.ContainsKey("--resident-experts"),
            "контрольные флаги содержат --resident-experts");
        Check(ControlQueryDefaults.EngineFlags.ContainsKey("--peer-exclusive"),
            "контрольные флаги содержат --peer-exclusive");

        using var env = new FakeUpdateEnvironment();
        using var updater = env.CreateUpdater(FixtureFetch(env.ReleaseResponses));
        var applied = await updater.RunPassAsync(CancellationToken.None);
        Check(applied.Stage == AutoUpdateStage.Completed, $"применение: {applied.Stage}");
        var activeFlags = env.Store.LoadPointer().Active?.EngineFlags;
        Check(activeFlags is not null &&
              activeFlags.ContainsKey("--resident-experts") &&
              activeFlags.ContainsKey("--peer-exclusive"),
            "активная версия после обновления хранит обязательные флаги запуска");

        // Фактическая передача сценарию переключения: скрипт-заглушка записывает аргументы.
        var scriptDir = Path.Combine(Path.GetTempPath(), "qwen-launcher-tests", "peer-flags-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scriptDir);
        var scriptPath = Path.Combine(scriptDir, "record-switch-args.ps1");
        File.WriteAllText(scriptPath,
            "Set-Content -LiteralPath (Join-Path $PSScriptRoot 'received-args.txt') -Value ($args -join '|')\n" +
            "Write-Output '{\"success\":true}'\n");
        var argsFile = Path.Combine(scriptDir, "received-args.txt");
        try
        {
            var config = new ScenarioCommandConfig
            {
                Executable = "pwsh.exe",
                Script = scriptPath,
                Args = ["-NoLogo", "-NoProfile", "-File", scriptPath],
            };
            var scenario = new ScriptEngineSwitchScenario(config);
            var target = new ActiveVersionRecord
            {
                Version = "0.7.2-test",
                BinaryPath = Path.Combine(scriptDir, "basalt-candidate.exe"),
                EngineFlags = ControlQueryDefaults.EngineFlags,
            };
            File.WriteAllText(target.BinaryPath, "candidate");
            var result = await scenario.SwitchAsync(
                new EngineSwitchRequest(target, null, 18132, "auto-update"), CancellationToken.None);
            Check(result.Success, $"сценарий переключения должен выполниться: {result.Error}");
            Check(File.Exists(argsFile), "скрипт-заглушка должен был записать аргументы");
            var received = File.ReadAllText(argsFile).Trim().Split('|');
            var list = received.ToList();
            Check(list.Contains("--target-binary") && list.Contains("--target-version") &&
                  list.Contains("--port") && list.Contains("--alias"),
            $"контрактные аргументы переданы: {string.Join("|", list)}");

            var idxResident = list.IndexOf("--resident-experts");
            var idxExclusive = list.IndexOf("--peer-exclusive");
            Check(idxResident >= 0 && idxExclusive >= 0,
                $"флаги --resident-experts/--peer-exclusive переданы сценарию: {string.Join("|", list)}");
            Check(idxResident + 1 < list.Count && list[idxResident + 1].StartsWith("--"),
                "--resident-experts передаётся без значения (следующий токен — флаг)");
            Check(idxExclusive == list.Count - 1 || list[idxExclusive + 1].StartsWith("--"),
                "--peer-exclusive передаётся без значения (флаг последний или за ним следует другой флаг)");
        }
        finally
        {
            try { Directory.Delete(scriptDir, true); } catch { }
        }
    }

    // ------------------------------------------------------------------ 22. сценарий сравнения недоступен — применение блокируется

    public static async Task ScenarioComparisonScenarioUnavailableBlocks()
    {
        // Сборка настроена, но сценарий сравнения недоступен: кандидат остаётся
        // непроверенным, применение блокируется конкретной причиной (вердикт
        // scenario_unavailable не «проваливается» в этап применения).
        using var env = new FakeUpdateEnvironment();
        using var updater = new AutoUpdater(
            env.Store, env.Profile,
            new CandidateBuilder(env.Build, env.Store),
            new ScriptComparisonScenario(null), // сценарий сравнения не настроен
            env.Switch, env.Idle, env.Probe,
            FixtureFetch(env.ReleaseResponses),
            new AutoUpdateOptions { IdlePollInterval = TimeSpan.FromMilliseconds(60) });

        var status = await updater.RunPassAsync(CancellationToken.None);
        Check(status.Stage == AutoUpdateStage.Failed, $"ожидался Failed, получено {status.Stage}");
        Check(status.Headline.Contains("сценарий", StringComparison.OrdinalIgnoreCase),
            $"заголовок называет причину: {status.Headline}");
        Check(status.BlockingStage?.Contains("сценарий") == true,
            $"блокирующий этап — сценарий сравнения: {status.BlockingStage}");
        Check(env.Switch.Calls.Count == 0, "без проверки переключение не выполняется");
        Check(env.Store.LoadPointer().Active?.Version == "0.7.1", "активная версия сохранена");
    }
}