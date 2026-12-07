using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace QwenLauncher.Core;

/// <summary>Обработка одного релиза в автообновлении (для дедупликации и журнала).</summary>
public sealed class ProcessedReleaseRecord
{
    [JsonPropertyName("tag")] public string Tag { get; init; } = "";
    [JsonPropertyName("upstream_revision")] public string? UpstreamRevision { get; init; }
    [JsonPropertyName("inputs_hash")] public string? InputsHash { get; init; }
    [JsonPropertyName("processed_at")] public DateTimeOffset ProcessedAt { get; init; }
    /// <summary>applied | skipped | failed:patch_conflict | failed:build_missing | failed:checksum | failed:verification | failed:start | failed:contract | failed:scenario</summary>
    [JsonPropertyName("outcome")] public string Outcome { get; init; } = "";
    [JsonPropertyName("detail")] public string? Detail { get; init; }
}

/// <summary>Прерванная операция: восстанавливается после перезапуска приложения.</summary>
public sealed class PendingOperationRecord
{
    [JsonPropertyName("run_id")] public string RunId { get; init; } = "";
    /// <summary>checking | building | verifying | waiting_idle | applying | verifying_active</summary>
    [JsonPropertyName("stage")] public string Stage { get; init; } = "";
    /// <summary>Уточнение этапа для восстановления: switching | verify | pin.</summary>
    [JsonPropertyName("sub_stage")] public string? SubStage { get; init; }
    [JsonPropertyName("candidate_manifest_path")] public string? CandidateManifestPath { get; init; }
    [JsonPropertyName("release_tag")] public string? ReleaseTag { get; init; }
    [JsonPropertyName("started_at")] public DateTimeOffset StartedAt { get; init; }
    [JsonPropertyName("detail")] public string? Detail { get; init; }
}

/// <summary>Состояние автообновления, хранимое локально.</summary>
public sealed class AutoUpdateState
{
    /// <summary>Переключатель «Автоматически обновлять Basalt». По умолчанию выключен.</summary>
    [JsonPropertyName("auto_enabled")] public bool AutoEnabled { get; init; }

    /// <summary>Последний обработанный релиз: тот же релиз не повторяется до изменения входов или явного повтора.</summary>
    [JsonPropertyName("last_processed_release")] public ProcessedReleaseRecord? LastProcessedRelease { get; init; }

    /// <summary>Прерванная операция для восстановления после перезапуска.</summary>
    [JsonPropertyName("pending_operation")] public PendingOperationRecord? PendingOperation { get; init; }

    [JsonPropertyName("last_run_at")] public DateTimeOffset? LastRunAt { get; init; }

    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public static AutoUpdateState? FromJson(string json)
    {
        try { return JsonSerializer.Deserialize<AutoUpdateState>(json, JsonOptions); }
        catch (JsonException) { return null; }
    }
}

/// <summary>Запись журнала автообновления (append-only, форматы UTC ISO).</summary>
public sealed record JournalEntry(
    DateTimeOffset Time,
    string RunId,
    string Stage,
    string Status,
    string? Detail)
{
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public string ToJsonLine() => JsonSerializer.Serialize(this, JsonOptions);

    public static JournalEntry? TryParseLine(string line)
    {
        try { return JsonSerializer.Deserialize<JournalEntry>(line, JsonOptions); }
        catch (JsonException) { return null; }
    }
}

/// <summary>
/// Локальное хранилище Launcher: указатель активной версии (атомарное переключение),
/// состояние автообновления и журнал операций. Все файлы создаются в каталоге
/// данных приложения; рабочий профиль Basalt и Harness не изменяются.
/// </summary>
public sealed class LauncherDataStore
{
    readonly object _writeLock = new();
    readonly string _dir;

    public string Directory => _dir;

    public string ActiveVersionPath => Path.Combine(_dir, "active-version.json");
    public string StatePath => Path.Combine(_dir, "auto-update-state.json");
    public string JournalPath => Path.Combine(_dir, "auto-update-journal.jsonl");
    public string CandidatesDirectory => Path.Combine(_dir, "candidates");
    public string ReportsDirectory => Path.Combine(_dir, "reports");

    public LauncherDataStore(string directory)
    {
        _dir = Path.GetFullPath(directory);
        System.IO.Directory.CreateDirectory(_dir);
        System.IO.Directory.CreateDirectory(CandidatesDirectory);
        System.IO.Directory.CreateDirectory(ReportsDirectory);
    }

    /// <summary>Каталог данных по умолчанию: рядом с файлом профиля, либо переопределение.</summary>
    public static string ResolveDefaultDirectory(BasaltProfile? profile)
    {
        var env = Environment.GetEnvironmentVariable("QWEN_LAUNCHER_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(env)) return Path.GetFullPath(env);
        var baseDir = profile?.ProfileDirectory ?? AppContext.BaseDirectory;
        return Path.Combine(baseDir, "qwen-launcher-data");
    }

    // ------------------------------------------------------------------ указатель активной версии

    public ActiveVersionPointer? LoadPointer()
    {
        try
        {
            if (!File.Exists(ActiveVersionPath)) return null;
            return ActiveVersionPointer.FromJson(File.ReadAllText(ActiveVersionPath));
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    public ActiveVersionRecord? LoadActiveVersion() => LoadPointer()?.Active;

    /// <summary>
    /// Атомарно фиксирует активную версию: предыдущая активная запись сохраняется
    /// в поле previous (для отката). Запись — временный файл + File.Replace.
    /// </summary>
    public void SaveActiveAtomic(ActiveVersionRecord target, ActiveVersionRecord? previous)
    {
        lock (_writeLock)
        {
            var current = LoadPointer();
            var pointer = new ActiveVersionPointer
            {
                FormatVersion = 1,
                Active = target,
                Previous = previous ?? current?.Active,
                UpdatedAt = DateTimeOffset.Now,
            };
            WriteTextAtomic(ActiveVersionPath, pointer.ToJson());
        }
    }

    /// <summary>Меняет активную и предыдущую версии местами (ручной откат).</summary>
    public ActiveVersionPointer? SwapActiveAndPrevious()
    {
        lock (_writeLock)
        {
            var current = LoadPointer();
            if (current?.Active is null || current.Previous is null) return null;
            var pointer = new ActiveVersionPointer
            {
                FormatVersion = 1,
                Active = current.Previous,
                Previous = current.Active,
                UpdatedAt = DateTimeOffset.Now,
            };
            WriteTextAtomic(ActiveVersionPath, pointer.ToJson());
            return pointer;
        }
    }

    // ------------------------------------------------------------------ состояние автообновления

    public AutoUpdateState LoadState()
    {
        try
        {
            if (File.Exists(StatePath))
                return AutoUpdateState.FromJson(File.ReadAllText(StatePath)) ?? new AutoUpdateState();
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return new AutoUpdateState();
    }

    public void SaveState(AutoUpdateState state)
    {
        lock (_writeLock) WriteTextAtomic(StatePath, state.ToJson());
    }

    /// <summary>Обновляет состояние копией-изменением (используется координатором).</summary>
    public void MutateState(Action<AutoUpdateStateBuilder> mutate)
    {
        lock (_writeLock)
        {
            var current = LoadState();
            var builder = new AutoUpdateStateBuilder(current);
            mutate(builder);
            WriteTextAtomic(StatePath, builder.Build().ToJson());
        }
    }

    // ------------------------------------------------------------------ журнал

    public void AppendJournal(string runId, string stage, string status, string? detail)
    {
        var entry = new JournalEntry(DateTimeOffset.Now, runId, stage, status, detail);
        lock (_writeLock)
        {
            try { File.AppendAllText(JournalPath, entry.ToJsonLine() + Environment.NewLine, Encoding.UTF8); }
            catch (IOException) { /* журнал не должен ронять операцию */ }
            catch (UnauthorizedAccessException) { }
        }
    }

    public IReadOnlyList<JournalEntry> ReadJournal(int tail = 100)
    {
        try
        {
            if (!File.Exists(JournalPath)) return [];
            var lines = File.ReadAllLines(JournalPath, Encoding.UTF8)
                .Where(l => !string.IsNullOrWhiteSpace(l));
            var entries = lines.Select(JournalEntry.TryParseLine).Where(e => e is not null).Cast<JournalEntry>().ToList();
            return entries.Count <= tail ? entries : entries[^tail..];
        }
        catch (IOException) { return []; }
        catch (UnauthorizedAccessException) { return []; }
    }

    // ------------------------------------------------------------------ манифесты и отчёты

    public string SaveCandidateManifest(CandidateManifest manifest)
    {
        var dir = Path.Combine(CandidatesDirectory, SafeName(manifest.ExperimentId));
        System.IO.Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "manifest.json");
        WriteTextAtomic(path, manifest.ToJson());
        return path;
    }

    public string SaveReport(string name, string json)
    {
        System.IO.Directory.CreateDirectory(ReportsDirectory);
        var path = Path.Combine(ReportsDirectory, SafeName(name) + ".json");
        WriteTextAtomic(path, json);
        return path;
    }

    public static string SafeName(string name)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        return name.Length == 0 ? "unnamed" : name;
    }

    // ------------------------------------------------------------------ атомарная запись

    /// <summary>
    /// Атомарная запись текста: временный файл в том же каталоге, затем атомарное
    /// перемещение поверх цели (MoveFileEx с MOVEFILE_REPLACE_EXISTING на NTFS —
    /// подмена каталожной записи, читатель не видит половины содержимого).
    /// File.Replace в этой среде недоступен, поэтому используется Move с заменой.
    /// </summary>
    static void WriteTextAtomic(string path, string text)
    {
        var dir = Path.GetDirectoryName(path)!;
        System.IO.Directory.CreateDirectory(dir);
        var tmp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(tmp, text, Encoding.UTF8);
            try
            {
                File.Move(tmp, path, overwrite: true);
            }
            catch (IOException)
            {
                // Файл может быть занят другим процессом — запасной вариант:
                // удалить цель и переместить временный файл.
                File.Delete(path);
                File.Move(tmp, path);
            }
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            throw;
        }
    }

    /// <summary>Мутатор состояния: методы изменяют состояние и возвращают тот же мутатор (цепочки).</summary>
    public sealed class AutoUpdateStateBuilder
    {
        AutoUpdateState _state;

        public AutoUpdateStateBuilder(AutoUpdateState state) => _state = state;

        public AutoUpdateStateBuilder WithAutoEnabled(bool enabled)
        {
            _state = new AutoUpdateState
            {
                AutoEnabled = enabled,
                LastProcessedRelease = _state.LastProcessedRelease,
                PendingOperation = _state.PendingOperation,
                LastRunAt = _state.LastRunAt,
            };
            return this;
        }

        public AutoUpdateStateBuilder WithLastProcessedRelease(ProcessedReleaseRecord? record)
        {
            _state = new AutoUpdateState
            {
                AutoEnabled = _state.AutoEnabled,
                LastProcessedRelease = record,
                PendingOperation = _state.PendingOperation,
                LastRunAt = _state.LastRunAt,
            };
            return this;
        }

        public AutoUpdateStateBuilder WithPendingOperation(PendingOperationRecord? pending)
        {
            _state = new AutoUpdateState
            {
                AutoEnabled = _state.AutoEnabled,
                LastProcessedRelease = _state.LastProcessedRelease,
                PendingOperation = pending,
                LastRunAt = _state.LastRunAt,
            };
            return this;
        }

        public AutoUpdateStateBuilder WithLastRun(DateTimeOffset at)
        {
            _state = new AutoUpdateState
            {
                AutoEnabled = _state.AutoEnabled,
                LastProcessedRelease = _state.LastProcessedRelease,
                PendingOperation = _state.PendingOperation,
                LastRunAt = at,
            };
            return this;
        }

        public AutoUpdateState Build() => _state;
    }
}