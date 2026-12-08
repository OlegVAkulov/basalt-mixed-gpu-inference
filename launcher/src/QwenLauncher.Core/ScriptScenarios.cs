using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace QwenLauncher.Core;

/// <summary>Команда сценария: исполняемый файл, скрипт и фиксированные аргументы.</summary>
public sealed class ScenarioCommandConfig
{
    public string Executable { get; set; } = "";
    public string Script { get; set; } = "";
    public string[] Args { get; set; } = [];
}

/// <summary>
/// Конфигурация локальных сценариев (файл updates-scenarios.local.json в каталоге
/// данных). Первая проверка подключает проверенный локальный сценарий как отдельную
/// команду с фиксированными аргументами; без конфигурации сценарий сообщает, что
/// недоступен, и обновление блокируется на конкретном этапе.
/// </summary>
public sealed class ScenarioConfiguration
{
    public ScenarioCommandConfig? Build { get; set; }
    public ScenarioCommandConfig? Compare { get; set; }
    public ScenarioCommandConfig? Switch { get; set; }

    public const string FileName = "updates-scenarios.local.json";

    public static ScenarioConfiguration Load(string dataDirectory)
    {
        try
        {
            var path = Path.Combine(dataDirectory, FileName);
            if (!File.Exists(path)) return new ScenarioConfiguration();
            return JsonSerializer.Deserialize<ScenarioConfiguration>(File.ReadAllText(path)) ?? new ScenarioConfiguration();
        }
        catch (IOException) { return new ScenarioConfiguration(); }
        catch (UnauthorizedAccessException) { return new ScenarioConfiguration(); }
        catch (JsonException) { return new ScenarioConfiguration(); }
    }
}

/// <summary>Результат запуска скрипта-сценария.</summary>
public sealed record ScriptRunResult(int ExitCode, string StdOut, string StdErr, string? StartError);

/// <summary>Общий запуск локальной команды сценария с фиксированными аргументами.</summary>
public static class ScriptScenarioRunner
{
    public static async Task<ScriptRunResult> RunAsync(
        ScenarioCommandConfig config,
        IEnumerable<string> fixedArgs,
        CancellationToken ct,
        int timeoutSeconds = 3600)
    {
        try
        {
            var scriptPath = Path.GetFullPath(config.Script);
            if (!File.Exists(scriptPath))
                return new ScriptRunResult(-1, "", "", $"Скрипт сценария не найден: {scriptPath}");

            var psi = new ProcessStartInfo
            {
                FileName = string.IsNullOrWhiteSpace(config.Executable) ? "pwsh.exe" : config.Executable,
                WorkingDirectory = Path.GetDirectoryName(scriptPath),
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            foreach (var a in config.Args) psi.ArgumentList.Add(a);
            foreach (var a in fixedArgs) psi.ArgumentList.Add(a);

            using var process = new Process { StartInfo = psi };
            // Чтение потоков возможно только после Start (иначе StandardOutput
            // недоступен): сначала запуск, затем задачи чтения до ожидания кода.
            process.Start();
            var outTask = process.StandardOutput.ReadToEndAsync(ct);
            var errTask = process.StandardError.ReadToEndAsync(ct);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
            try
            {
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                try { process.Kill(entireProcessTree: true); } catch { /* тестовая уборка */ }
                return new ScriptRunResult(-1, await outTask, await errTask,
                    $"Сценарий не завершился за {timeoutSeconds} с и остановлен (это дочерний процесс сценария).");
            }

            return new ScriptRunResult(process.ExitCode, await outTask, await errTask, null);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return new ScriptRunResult(-1, "", "", $"Не удалось запустить сценарий: {ex.Message}");
        }
    }
}

/// <summary>
/// Сборка кандидата проверенным локальным сценарием (отдельная команда с
/// фиксированными аргументами). Скрипт обязан вернуть JSON-результат в stdout.
/// </summary>
public sealed class ScriptEngineBuildScenario : IEngineBuildScenario
{
    readonly ScenarioCommandConfig? _config;

    public ScriptEngineBuildScenario(ScenarioCommandConfig? config) => _config = config;

    public async Task<BuildScenarioOutcome> BuildAsync(BuildScenarioRequest request, CancellationToken ct)
    {
        if (_config is null || string.IsNullOrWhiteSpace(_config.Script))
            return new BuildScenarioOutcome(false, null, null, null, null,
                BuildBlockingStage.ScenarioUnavailable,
                "Проверенный локальный сценарий сборки не настроен: укажите его в " +
                $"{ScenarioConfiguration.FileName} (каталог данных). Официальный Windows-бинарник upstream не заменяет нашу Peer-сборку.",
                null, null, null);

        var fixedArgs = new List<string>
        {
            "--release-tag", request.ReleaseTag,
            "--upstream-revision", request.UpstreamCommit,
            "--build-dir", request.BuildDirectory,
            "--patch-ids", string.Join(",", request.Patches.Select(p => p.AppliedCommit)),
        };
        if (request.WeightsPath is not null) fixedArgs.AddRange(["--weights-path", request.WeightsPath]);
        if (request.WeightsSha256 is not null) fixedArgs.AddRange(["--weights-sha", request.WeightsSha256]);

        var run = await ScriptScenarioRunner.RunAsync(_config, fixedArgs, ct).ConfigureAwait(false);
        if (run.StartError is not null)
            return new BuildScenarioOutcome(false, null, null, null, null,
                BuildBlockingStage.ScenarioUnavailable, run.StartError, run.StdErr, null, null);

        var json = LastJsonObject(run.StdOut);
        if (json is null)
            return new BuildScenarioOutcome(false, null, null, null, null,
                BuildBlockingStage.BuildMissing,
                $"Сценарий сборки не вернул JSON-результат (код {run.ExitCode}).",
                Tail(run.StdErr, run.StdOut), null, null);

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var success = root.TryGetProperty("success", out var s) && s.ValueKind == JsonValueKind.True;
            string? Stage(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            var blocking = Stage("blocking_stage") switch
            {
                "patch_conflict" => BuildBlockingStage.PatchConflict,
                "build_missing" => BuildBlockingStage.BuildMissing,
                "checksum_mismatch" => BuildBlockingStage.ChecksumMismatch,
                "scenario_unavailable" => BuildBlockingStage.ScenarioUnavailable,
                "build_timeout" => BuildBlockingStage.BuildTimeout,
                _ => BuildBlockingStage.None,
            };

            Dictionary<string, string>? profile = null;
            if (root.TryGetProperty("profile", out var prof) && prof.ValueKind == JsonValueKind.Object)
            {
                profile = [];
                foreach (var prop in prof.EnumerateObject())
                    if (prop.Value.ValueKind == JsonValueKind.String) profile[prop.Name] = prop.Value.GetString()!;
            }

            return new BuildScenarioOutcome(success, Stage("binary_path"), Stage("binary_sha256"),
                Stage("build_revision"), Stage("version"), success ? BuildBlockingStage.None : blocking,
                Stage("error"), Tail(run.StdErr, run.StdOut), Stage("weights_sha256"), profile);
        }
        catch (JsonException ex)
        {
            return new BuildScenarioOutcome(false, null, null, null, null,
                BuildBlockingStage.BuildMissing, $"Ответ сценария сборки не разобран: {ex.Message}", null, null, null);
        }
    }

    internal static string? LastJsonObject(string text)
    {
        // Скрипт может печатать журнал до JSON: берём последний сбалансированный объект.
        var depth = 0;
        var start = -1;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '{') { if (depth == 0) start = i; depth++; }
            else if (text[i] == '}')
            {
                depth--;
                if (depth == 0 && start >= 0) return text[start..(i + 1)];
            }
        }
        return null;
    }

    static string? Tail(string? preferred, string fallback)
    {
        var text = !string.IsNullOrWhiteSpace(preferred) ? preferred : fallback;
        if (string.IsNullOrWhiteSpace(text)) return null;
        var lines = text.Trim().Split('\n');
        return string.Join(Environment.NewLine, lines.TakeLast(10));
    }
}

/// <summary>Переключение рабочего движка проверенным локальным сценарием (первый
/// проход — активационный сценарий с фиксированными аргументами).</summary>
public sealed class ScriptEngineSwitchScenario : IEngineSwitchScenario
{
    readonly ScenarioCommandConfig? _config;

    public ScriptEngineSwitchScenario(ScenarioCommandConfig? config) => _config = config;

    public async Task<EngineSwitchResult> SwitchAsync(EngineSwitchRequest request, CancellationToken ct)
    {
        if (_config is null || string.IsNullOrWhiteSpace(_config.Script))
            return new EngineSwitchResult(false,
                "Проверенный локальный сценарий переключения не настроен: укажите его в " +
                $"{ScenarioConfiguration.FileName} (каталог данных).", null, null);

        var flags = request.Target.EngineFlags ?? ControlQueryDefaults.EngineFlags;
        var fixedArgs = new List<string>
        {
            "--target-binary", request.Target.BinaryPath,
            "--target-version", request.Target.Version,
            "--port", request.Port.ToString(),
            "--alias", ControlQueryDefaults.ModelAlias,
        };
        if (request.Previous is { } prev && !string.IsNullOrWhiteSpace(prev.BinaryPath))
            fixedArgs.AddRange(["--previous-binary", prev.BinaryPath]);
        // Флаги передаются парами «ключ [значение]»: флаги без аргумента
        // (--resident-experts, --peer-exclusive) идут одним ключом.
        foreach (var (key, value) in flags)
        {
            fixedArgs.Add(key);
            if (!string.IsNullOrEmpty(value)) fixedArgs.Add(value);
        }

        var run = await ScriptScenarioRunner.RunAsync(_config, fixedArgs, ct, timeoutSeconds: 1800).ConfigureAwait(false);
        if (run.StartError is not null)
            return new EngineSwitchResult(false, run.StartError, run.StdErr, null);

        var json = ScriptEngineBuildScenario.LastJsonObject(run.StdOut);
        if (json is null)
            return new EngineSwitchResult(false,
                $"Сценарий переключения не вернул JSON-результат (код {run.ExitCode}).",
                TailText(run.StdErr, run.StdOut), null);

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var success = root.TryGetProperty("success", out var s) && s.ValueKind == JsonValueKind.True;
            var error = root.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;
            int? pid = root.TryGetProperty("pid", out var p) && p.ValueKind == JsonValueKind.Number ? p.GetInt32() : null;
            return new EngineSwitchResult(success, error, TailText(run.StdErr, run.StdOut), pid);
        }
        catch (JsonException ex)
        {
            return new EngineSwitchResult(false, $"Ответ сценария переключения не разобран: {ex.Message}", null, null);
        }
    }

    static string? TailText(string? preferred, string fallback)
    {
        var text = !string.IsNullOrWhiteSpace(preferred) ? preferred : fallback;
        if (string.IsNullOrWhiteSpace(text)) return null;
        return string.Join(Environment.NewLine, text.Trim().Split('\n').TakeLast(10));
    }
}