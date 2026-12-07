using System.Text.Json;
using System.Text.Json.Serialization;

namespace QwenLauncher.Core;

/// <summary>
/// Настройки локального запуска, читаемые из basalt-profile.local.json.
/// Файл не изменяется приложением и служит единственным источником контракта:
/// адрес, идентификатор модели, путь скрипта запуска и его аргументы.
/// </summary>
public sealed class BasaltProfile
{
    public const string FileName = "basalt-profile.local.json";
    public const string ExpectedService = "basalt";

    [JsonPropertyName("baseUrl")] public string BaseUrl { get; init; } = "";
    [JsonPropertyName("model")] public string Model { get; init; } = "";
    [JsonPropertyName("maxContext")] public long MaxContext { get; init; }
    [JsonPropertyName("harnessProfile")] public string HarnessProfile { get; init; } = "";
    [JsonPropertyName("launcherPath")] public string LauncherPath { get; init; } = "";
    [JsonPropertyName("launcherArgs")] public string[] LauncherArgs { get; init; } = [];
    [JsonPropertyName("launcherExecutable")] public string LauncherExecutable { get; init; } = "pwsh.exe";

    /// <summary>Путь файла, из которого прочитан профиль (заполняется Load).</summary>
    [JsonIgnore] public string? SourcePath { get; private set; }

    /// <summary>Каталог файла профиля — базовый каталог локального хранилища Launcher.</summary>
    [JsonIgnore] public string? ProfileDirectory =>
        SourcePath is null ? null : Path.GetDirectoryName(Path.GetFullPath(SourcePath));

    [JsonIgnore] public Uri BaseUri => new(BaseUrl.TrimEnd('/') + "/");
    [JsonIgnore] public Uri HealthUri => new(BaseUri, "health");
    [JsonIgnore] public Uri LoadUri => new(BaseUri, "v1/load");
    [JsonIgnore] public Uri UnloadUri => new(BaseUri, "v1/unload");

    /// <summary>Постоянный адрес подключения Harness, например http://127.0.0.1:18131/v1.</summary>
    [JsonIgnore] public string HarnessAddress => BaseUrl.TrimEnd('/') + "/v1";

    [JsonIgnore] public int Port => BaseUri.Port;

    public static BasaltProfile Load(string? explicitPath = null)
    {
        var candidates = CandidatePaths(explicitPath).ToList();
        foreach (var path in candidates)
        {
            if (!File.Exists(path)) continue;

            BasaltProfile? profile;
            try
            {
                var json = File.ReadAllText(path);
                profile = JsonSerializer.Deserialize<BasaltProfile>(json, JsonSerializerOptions.Web);
            }
            catch (JsonException ex)
            {
                throw new InvalidOperationException($"Файл {path} повреждён: {ex.Message}", ex);
            }

            if (profile is null)
                throw new InvalidOperationException($"Файл {path} не содержит корректного JSON-объекта.");

            profile.SourcePath = path;
            profile.Validate(path);
            return profile;
        }

        throw new FileNotFoundException(
            $"Файл настроек {FileName} не найден. Проверены пути:{Environment.NewLine}{string.Join(Environment.NewLine, candidates)}");
    }

    /// <summary>
    /// Пути поиска файла настроек. Запуск из ярлыка не должен зависеть от текущей папки,
    /// поэтому кроме каталога приложения и текущей директории проверяются вышележащие каталоги
    /// (приложение может лежать в подпапке проекта, например publish\QwenLauncher).
    /// </summary>
    static IEnumerable<string> CandidatePaths(string? explicitPath)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? Normalize(string? p)
        {
            if (string.IsNullOrWhiteSpace(p)) return null;
            try { return Path.GetFullPath(p); } catch { return p; }
        }

        var baseDir = AppContext.BaseDirectory;
        var rawCandidates = new[]
        {
            explicitPath,
            Path.Combine(baseDir, FileName),
            Path.GetFullPath(Path.Combine(baseDir, "..", FileName)),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", FileName)),
            Path.Combine(Environment.CurrentDirectory, FileName),
        };

        foreach (var raw in rawCandidates)
        {
            var full = Normalize(raw);
            if (full is not null && seen.Add(full)) yield return full;
        }
    }

    void Validate(string sourcePath)
    {
        if (!Uri.TryCreate(BaseUrl, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException($"Файл {sourcePath}: baseUrl «{BaseUrl}» не является корректным http-адресом.");
        }

        if (string.IsNullOrWhiteSpace(Model))
            throw new InvalidOperationException($"Файл {sourcePath}: не задан идентификатор модели (model).");

        if (MaxContext <= 0)
            throw new InvalidOperationException($"Файл {sourcePath}: maxContext должен быть больше нуля.");

        if (string.IsNullOrWhiteSpace(LauncherPath))
            throw new InvalidOperationException($"Файл {sourcePath}: не задан путь скрипта запуска (launcherPath).");

        if (string.IsNullOrWhiteSpace(LauncherExecutable))
            throw new InvalidOperationException($"Файл {sourcePath}: не задано приложение запуска (launcherExecutable).");
    }
}
