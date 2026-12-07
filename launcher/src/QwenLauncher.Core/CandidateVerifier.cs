using System.Text.Json;
using System.Text.Json.Serialization;

namespace QwenLauncher.Core;

/// <summary>Одна проверка контрольного сравнения.</summary>
/// <param name="KnownDefect">Известный дефект исходной версии (присутствует в обеих ветках) — не регрессия.</param>
public sealed record ComparisonCheck(string Name, bool Passed, bool KnownDefect, string? Detail);

/// <summary>Результат одной ветки сравнения (кандидат или активная версия).</summary>
public sealed record ArmReport(
    string Version,
    string? SourceRevision,
    string? BinarySha256,
    IReadOnlyList<ComparisonCheck> Checks,
    IReadOnlyDictionary<string, double?> Measurements);

/// <summary>Итоги контрольного сравнения кандидата и активной версии на одинаковых входах.</summary>
public sealed class ComparisonReport
{
    /// <summary>ok | ok_with_known_defects | manual_activation_required | failed | scenario_unavailable</summary>
    [JsonPropertyName("verdict")] public string Verdict { get; set; } = "";
    [JsonPropertyName("verdict_detail")] public string? VerdictDetail { get; set; }
    [JsonPropertyName("verification_id")] public string VerificationId { get; set; } = "";
    [JsonPropertyName("candidate")] public ArmReport? Candidate { get; set; }
    [JsonPropertyName("active")] public ArmReport? Active { get; set; }
    [JsonPropertyName("new_failures")] public IReadOnlyList<ComparisonCheck> NewFailures { get; set; } = [];
    [JsonPropertyName("known_defects")] public IReadOnlyList<ComparisonCheck> KnownDefects { get; set; } = [];
    /// <summary>Прирост скорости не обязателен — значение носит информационный характер.</summary>
    [JsonPropertyName("speed_improved")] public bool SpeedImproved { get; set; }
    [JsonPropertyName("completed_at")] public DateTimeOffset CompletedAt { get; set; } = DateTimeOffset.Now;

    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public static ComparisonReport? FromJson(string json)
    {
        try { return JsonSerializer.Deserialize<ComparisonReport>(json, JsonOptions); }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// Вердикт по правилам приёмки: новый сбой или ухудшение корректности требует
    /// ручной активации с указанием конкретного исключения; известный дефект обеих
    /// версий показывается, но не блокирует; прирост скорости не обязателен.
    /// </summary>
    public static string EvaluateVerdict(ComparisonReport report)
    {
        if (report.NewFailures.Count > 0)
        {
            report.Verdict = "manual_activation_required";
            var names = string.Join(", ", report.NewFailures.Select(f => f.Name));
            report.VerdictDetail =
                $"Новый сбой или ухудшение корректности у кандидата: {names}. " +
                "Автоматическое применение заблокировано; для активации требуется ручное разрешение " +
                "владельца с указанием конкретного исключения.";
            return report.Verdict;
        }

        if (report.KnownDefects.Count > 0)
        {
            report.Verdict = "ok_with_known_defects";
            var names = string.Join(", ", report.KnownDefects.Select(d => d.Name));
            report.VerdictDetail =
                $"Известный дефект исходной версии (присутствует в обеих ветках): {names}. " +
                "Новых регрессий не обнаружено; прирост скорости не обязателен.";
            return report.Verdict;
        }

        report.Verdict = "ok";
        report.VerdictDetail = report.SpeedImproved
            ? "Все проверки пройдены; зафиксирован прирост скорости."
            : "Все проверки пройдены; значимого прироста скорости нет (он не обязателен).";
        return report.Verdict;
    }

    /// <summary>Классификация сбоев: новый сбой против известного дефекта исходной версии.</summary>
    public static void Classify(ComparisonReport report)
    {
        var candidateChecks = report.Candidate?.Checks ?? [];
        var activeChecks = report.Active?.Checks ?? [];
        var activeByName = activeChecks.ToDictionary(c => c.Name, StringComparer.Ordinal);

        var newFailures = new List<ComparisonCheck>();
        var knownDefects = new List<ComparisonCheck>();
        foreach (var check in candidateChecks)
        {
            if (check.Passed) continue;
            var activeCheck = activeByName.GetValueOrDefault(check.Name);
            if (activeCheck is { Passed: false, KnownDefect: true })
                knownDefects.Add(check with { KnownDefect = true });
            else
                newFailures.Add(check with { KnownDefect = false });
        }

        // Известный дефект, который в активной ветке прошёл проверку, — тоже не регрессия кандидата,
        // но и не «дефект обеих версий»: показываем его отдельно в подробностях отчёта.
        report.NewFailures = newFailures;
        report.KnownDefects = knownDefects;
        EvaluateVerdict(report);
    }
}

/// <summary>Параметры контрольных запросов сравнения.</summary>
public sealed record ControlQueryOptions
{
    public string HarnessAddress { get; init; } = ControlQueryDefaults.HarnessAddress;
    public string ModelAlias { get; init; } = ControlQueryDefaults.ModelAlias;
    public long MaxContext { get; init; } = ControlQueryDefaults.MaxContext;
    public bool RelaxedDrafting { get; init; } = ControlQueryDefaults.RelaxedDrafting;
    public int TestPort { get; init; } = 18132;
    public int WorkingPort { get; init; } = 18131;
}

/// <summary>Запрос контрольного сравнения кандидата и активной версии.</summary>
public sealed record ComparisonRequest(
    CandidateManifest Candidate,
    ActiveVersionRecord? Active,
    ControlQueryOptions Query,
    string ReportDirectory);

/// <summary>Сценарий контрольного сравнения: одинаковые входы, отдельный тестовый порт.</summary>
public interface IComparisonScenario
{
    Task<ComparisonReport?> RunAsync(ComparisonRequest request, CancellationToken ct);
}

/// <summary>
/// Контрольная проверка на отдельном порту 18132: загрузка обеих карт, контракт API,
/// холодный длинный запрос, повтор с кэшем, Vision, точный обычный вызов инструмента
/// и результат после него. Измеряются TTFT, prefill, decode, RAM и VRAM; результаты
/// сохраняются в отчёте. Первая проверка подключает проверенный локальный сценарий
/// (compare-peer-releases.py и подобные) как команду с фиксированными аргументами.
/// </summary>
public sealed class ScriptComparisonScenario : IComparisonScenario
{
    readonly ScenarioCommandConfig? _config;

    public ScriptComparisonScenario(ScenarioCommandConfig? config) => _config = config;

    public async Task<ComparisonReport?> RunAsync(ComparisonRequest request, CancellationToken ct)
    {
        if (_config is null || string.IsNullOrWhiteSpace(_config.Script))
            return new ComparisonReport
            {
                VerificationId = request.Candidate.ExperimentId,
                Verdict = "scenario_unavailable",
                VerdictDetail = "Проверенный локальный сценарий сравнения не настроен: укажите его в " +
                                $"{ScenarioConfiguration.FileName} (каталог данных).",
            };

        var q = request.Query;
        var fixedArgs = new List<string>
        {
            "--candidate-manifest", request.Candidate.BinaryPath,
            "--candidate-version", request.Candidate.Version,
            "--active-binary", request.Active?.BinaryPath ?? "",
            "--active-version", request.Active?.Version ?? "",
            "--test-port", q.TestPort.ToString(),
            "--working-port", q.WorkingPort.ToString(),
            "--report-dir", request.ReportDirectory,
            "--relaxed-drafting", q.RelaxedDrafting ? "true" : "false",
            "--max-context", q.MaxContext.ToString(),
            "--alias", q.ModelAlias,
        };

        var run = await ScriptScenarioRunner.RunAsync(_config, fixedArgs, ct, timeoutSeconds: 5400).ConfigureAwait(false);
        if (run.StartError is not null)
            return new ComparisonReport
            {
                VerificationId = request.Candidate.ExperimentId,
                Verdict = "scenario_unavailable",
                VerdictDetail = run.StartError,
            };

        // Сценарий пишет отчёт JSON в каталог отчётов; читаем последний созданный файл.
        ComparisonReport? parsed = null;
        try
        {
            if (Directory.Exists(request.ReportDirectory))
            {
                var newest = new DirectoryInfo(request.ReportDirectory)
                    .EnumerateFiles("*.json")
                    .OrderByDescending(f => f.LastWriteTimeUtc)
                    .FirstOrDefault();
                if (newest is not null) parsed = ComparisonReport.FromJson(File.ReadAllText(newest.FullName));
            }
        }
        catch (IOException) { /* читаем то, что удалось */ }

        if (parsed is null)
        {
            var json = ScriptEngineBuildScenario.LastJsonObject(run.StdOut);
            if (json is not null) parsed = ComparisonReport.FromJson(json);
        }

        parsed ??= new ComparisonReport
        {
            VerificationId = request.Candidate.ExperimentId,
            Verdict = "failed",
            VerdictDetail = $"Сценарий сравнения не вернул отчёт (код {run.ExitCode}).",
        };
        if (string.IsNullOrEmpty(parsed.VerificationId)) parsed.VerificationId = request.Candidate.ExperimentId;
        ComparisonReport.Classify(parsed);
        // Отчёт сохраняет координатор автообновления (единое место записи).
        return parsed;
    }
}