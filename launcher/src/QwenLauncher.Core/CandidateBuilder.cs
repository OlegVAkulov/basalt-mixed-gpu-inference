using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace QwenLauncher.Core;

/// <summary>Блокирующий этап подготовки кандидата (конкретная причина, почему обновление не собрано).</summary>
public enum BuildBlockingStage
{
    None,
    /// <summary>Патчи закреплённой серии конфликтуют с выбранный ревизией.</summary>
    PatchConflict,
    /// <summary>Сборка отсутствует: бинарник не создан или не найден.</summary>
    BuildMissing,
    /// <summary>Контрольная сумма не совпала: бинарник или веса.</summary>
    ChecksumMismatch,
    /// <summary>Проверенный локальный сценарий сборки не настроен или недоступен.</summary>
    ScenarioUnavailable,
    /// <summary>Команда сборки не завершилась в отведённое время (зависание этапа).</summary>
    BuildTimeout,
}

/// <summary>Запрос проверенному локальному сценарию сборки (отдельная команда с фиксированными аргументами).</summary>
public sealed record BuildScenarioRequest(
    string ReleaseTag,
    string UpstreamCommit,
    string BuildDirectory,
    IReadOnlyList<PinnedPatch> Patches,
    string? WeightsPath,
    string? WeightsSha256,
    string? CurrentBinaryPath);

/// <summary>Результат сценария сборки.</summary>
public sealed record BuildScenarioOutcome(
    bool Success,
    string? BinaryPath,
    string? BinarySha256,
    string? BuildRevision,
    string? Version,
    BuildBlockingStage BlockingStage,
    string? Error,
    string? LogTail,
    string? WeightsSha256,
    IReadOnlyDictionary<string, string>? Profile);

/// <summary>
/// Сценарий подготовки сборки: первая проверка подключает проверенный локальный
/// сценарий как отдельную команду с фиксированными аргументами. Официальный
/// Windows-бинарник upstream не используется вместо нашей Peer-сборки.
/// </summary>
public interface IEngineBuildScenario
{
    Task<BuildScenarioOutcome> BuildAsync(BuildScenarioRequest request, CancellationToken ct);
}

/// <summary>Контрольные параметры рабочей конфигурации (RTX 5060 Ti + RTX 3060, 500 000, KV int8 и т.д.).</summary>
public static class ControlQueryDefaults
{
    public const string HarnessAddress = "http://127.0.0.1:18131/v1";
    public const string ModelAlias = "qwen4-35b-a3b-nvfp4-win-500000-peer";
    public const string GpuMode = "peer";
    public const long MaxContext = 500000;
    public const int ExpertCache = 4600;

    /// <summary>Флаги контрольного запуска движка (совместимы с манифестом candidate.json).</summary>
    public static readonly IReadOnlyDictionary<string, string> EngineFlags = new Dictionary<string, string>
    {
        ["--alias"] = ModelAlias,
        ["--host"] = "127.0.0.1",
        ["--gpu"] = "0,1",
        ["--max-context"] = MaxContext.ToString(),
        ["--max-running"] = "1",
        ["--kv"] = "int8",
        ["--ple-io"] = "direct",
        ["--vision"] = "dynamic",
        ["--spec"] = "8",
        ["--gpu-mode"] = GpuMode,
        ["--expert-cache"] = ExpertCache.ToString(),
        ["--vram-reserve-mib"] = "1024",
        ["--peer-reserve-mib"] = "600",
        ["--ram-reserve-mib"] = "4096",
        ["--drafter"] = "mtp",
        ["--suffix-draft"] = "0",
        // Флаги измеренного снижения расхода RAM. Пустое значение — флаг без
        // аргумента: сценарий переключения передаёт движку ключ без значения.
        ["--resident-experts"] = "",
        ["--peer-exclusive"] = "",
    };

    /// <summary>
    /// Обязательные флаги запуска движка. Они явно передаются в манифест кандидата,
    /// проверяются координатором перед применением и сценарием переключения при
    /// запуске; без них обновление не применяется (нужны для измеренного снижения RAM).
    /// </summary>
    public static readonly IReadOnlyList<string> RequiredPeerFlags = ["--resident-experts", "--peer-exclusive"];

    /// <summary>Строгий режим контрольных запросов: relaxed_drafting=false.</summary>
    public const bool RelaxedDrafting = false;
}

/// <summary>Результат подготовки кандидата.</summary>
public sealed record CandidateBuildResult(
    bool Success,
    CandidateManifest? Manifest,
    string? ManifestPath,
    BuildBlockingStage BlockingStage,
    string? Error);

/// <summary>
/// Подготовка кандидата обновления: каталог сборки отделён от рабочих путей,
/// закреплённая серия патчей применяется сценарием сборки, хеши бинарника и весов
/// пересчитываются фактически. При конфликте патчей, отсутствии сборки или
/// несовпадении контрольной суммы активная версия сохраняется, возвращается
/// конкретный блокирующий этап.
/// </summary>
public sealed class CandidateBuilder
{
    readonly IEngineBuildScenario _scenario;
    readonly LauncherDataStore _store;

    public CandidateBuilder(IEngineBuildScenario scenario, LauncherDataStore store)
    {
        _scenario = scenario;
        _store = store;
    }

    public async Task<CandidateBuildResult> PrepareAsync(string releaseTag, string upstreamCommit, CancellationToken ct)
    {
        var inputsHash = PinnedPatchSeries.InputsHash;
        var experimentId = $"{DateTime.UtcNow:yyyyMMddHHmmssZ}-{LauncherDataStore.SafeName(releaseTag.TrimStart('v'))}-{inputsHash[..12]}";
        var buildDir = Path.Combine(_store.CandidatesDirectory, experimentId, "build");
        Directory.CreateDirectory(buildDir);

        // При обновлении движка используются текущие проверенные веса: новый пак —
        // отдельный кандидат, сборка движка веса не меняет.
        var active = _store.LoadActiveVersion();
        var weightsSha = active?.WeightsSha256;
        var weightsPath = active?.WeightsPath;

        var outcome = await _scenario.BuildAsync(
            new BuildScenarioRequest(releaseTag, upstreamCommit, buildDir, PinnedPatchSeries.Patches,
                weightsPath, weightsSha, active?.BinaryPath),
            ct).ConfigureAwait(false);

        if (!outcome.Success)
        {
            var stage = outcome.BlockingStage == BuildBlockingStage.None
                ? BuildBlockingStage.BuildMissing
                : outcome.BlockingStage;
            _store.AppendJournal(experimentId, "building", "failed",
                $"{DescribeBlocking(stage)}: {outcome.Error}");
            return new CandidateBuildResult(false, null, null, stage, outcome.Error);
        }

        // Фактический хеш бинарника: заявленное сценарием значение должно совпадать.
        if (string.IsNullOrWhiteSpace(outcome.BinaryPath) || !File.Exists(outcome.BinaryPath))
        {
            _store.AppendJournal(experimentId, "building", "failed", "Сборка отсутствует: бинарник не найден.");
            return new CandidateBuildResult(false, null, null, BuildBlockingStage.BuildMissing,
                $"Сборка отсутствует: {outcome.BinaryPath ?? "путь не задан"}");
        }

        string actualSha;
        try { actualSha = await Sha256FileAsync(outcome.BinaryPath, ct).ConfigureAwait(false); }
        catch (Exception ex)
        {
            return new CandidateBuildResult(false, null, null, BuildBlockingStage.ChecksumMismatch,
                $"Не удалось вычислить SHA-256 бинарника: {ex.Message}");
        }

        if (!string.Equals(actualSha, outcome.BinarySha256, StringComparison.OrdinalIgnoreCase))
        {
            var error = $"Контрольная сумма бинарника не совпала: ожидалось {outcome.BinarySha256 ?? "—"}, фактически {actualSha}.";
            _store.AppendJournal(experimentId, "building", "failed", error);
            return new CandidateBuildResult(false, null, null, BuildBlockingStage.ChecksumMismatch, error);
        }

        // Веса: обновление движка использует текущие проверенные веса. Изменение
        // NVFP4-пака — отдельный кандидат, сборка движка веса не подменяет.
        if (!string.IsNullOrEmpty(weightsSha) && !string.IsNullOrEmpty(outcome.WeightsSha256) &&
            !string.Equals(weightsSha, outcome.WeightsSha256, StringComparison.OrdinalIgnoreCase))
        {
            var error = $"Изменение NVFP4-пака при обновлении движка недопустимо: текущий проверенный SHA-256 весов {CandidateBuilder.Short(weightsSha)}, сценарий сборки вернул {CandidateBuilder.Short(outcome.WeightsSha256)}. Изменения пака показываются отдельно.";
            _store.AppendJournal(experimentId, "building", "failed", error);
            return new CandidateBuildResult(false, null, null, BuildBlockingStage.ChecksumMismatch, error);
        }

        var manifest = new CandidateManifest
        {
            FormatVersion = CandidateManifest.CurrentFormatVersion,
            Version = outcome.Version ?? releaseTag.TrimStart('v'),
            ApprovedForActivation = false, // активация только после проверки и отдельного действия
            ExperimentId = experimentId,
            UpstreamRevision = upstreamCommit,
            SourceRevision = outcome.BuildRevision ?? "",
            BinaryPath = outcome.BinaryPath,
            BinarySha256 = actualSha,
            WeightsSha256 = weightsSha ?? "",
            PatchIds = PinnedPatchSeries.PatchIds,
            PatchSeries = PinnedPatchSeries.Patches,
            Profile = outcome.Profile ?? ControlQueryDefaults.EngineFlags,
        };

        var manifestPath = _store.SaveCandidateManifest(manifest);
        _store.AppendJournal(experimentId, "building", "ok",
            $"Кандидат подготовлен: {manifest.Version}, сборка {Short(manifest.SourceRevision)}, бинарник {Short(actualSha)}.");
        return new CandidateBuildResult(true, manifest, manifestPath, BuildBlockingStage.None, null);
    }

    public static string DescribeBlocking(BuildBlockingStage stage) => stage switch
    {
        BuildBlockingStage.PatchConflict => "конфликт патчей закреплённой серии",
        BuildBlockingStage.BuildMissing => "сборка отсутствует",
        BuildBlockingStage.ChecksumMismatch => "несовпадение контрольной суммы",
        BuildBlockingStage.ScenarioUnavailable => "проверенный локальный сценарий недоступен",
        BuildBlockingStage.BuildTimeout => "таймаут этапа сборки: команда не завершилась в отведённое время",
        _ => "неизвестный блокирующий этап",
    };

    public static async Task<string> Sha256FileAsync(string path, CancellationToken ct)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var sha = SHA256.Create();
        var hash = await sha.ComputeHashAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static string Short(string? sha) =>
        string.IsNullOrEmpty(sha) || sha.Length <= 12 ? sha ?? "—" : sha[..12];
}