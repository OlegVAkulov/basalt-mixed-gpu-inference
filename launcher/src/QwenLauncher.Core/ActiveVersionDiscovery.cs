using System.Text.RegularExpressions;

namespace QwenLauncher.Core;

/// <summary>
/// Первичное определение активной версии Basalt по рабочему профилю (только чтение):
/// штатный скрипт запуска ($Root, $engine, $source, $binary, $weights, $modelAlias),
/// downloads/model-verified.json и CMakeLists.txt рабочей сборки. Результат —
/// запись активной версии для локального указателя; рабочий профиль и процессы
/// не изменяются. Догадок по имени папки исходников нет: каталог и ревизия
/// берутся из фактических метаданных скрипта запуска.
/// </summary>
public static class ActiveVersionDiscovery
{
    public static ActiveVersionRecord? TryDiscover(BasaltProfile? profile)
    {
        try
        {
            var scriptPath = profile?.LauncherPath;
            if (string.IsNullOrWhiteSpace(scriptPath) || !File.Exists(scriptPath)) return null;

            var text = File.ReadAllText(scriptPath);

            var root = MatchGroup(text, @"\$Root\s*=\s*['""]([^'""]+)['""]")?.Replace('/', Path.DirectorySeparatorChar);
            if (root is null || !System.IO.Directory.Exists(root)) return null;

            var engineRel = MatchGroup(text, @"\$engine\s*=\s*Join-Path\s+\$Root\s+['""]([^'""]+)['""]");
            var source = MatchGroup(text, @"\$source\s*=\s*['""]([0-9a-fA-F]{40})['""]");
            var binarySha = MatchGroup(text, @"\$binary\s*=\s*['""]([0-9a-fA-F]{64})['""]");
            var weightsSha = MatchGroup(text, @"\$weights\s*=\s*['""]([0-9a-fA-F]{64})['""]");

            string? binaryPath = null;
            if (engineRel is not null)
            {
                var parts = engineRel.Split('/', StringSplitOptions.RemoveEmptyEntries);
                binaryPath = Path.Combine(new[] { root }.Concat(parts.Select(p => p.Replace('/', Path.DirectorySeparatorChar))).ToArray());
            }

            var modelRel = MatchGroup(text, @"\$model\s*=\s*Join-Path\s+\$Root\s+['""]([^'""]+)['""]");
            string? weightsPath = modelRel is null
                ? null
                : Path.Combine(new[] { root }.Concat(modelRel.Split('/').Select(p => p.Replace('/', Path.DirectorySeparatorChar))).ToArray());

            // Сверка хеша весов с локальными метаданными рабочего профиля (downloads/model-verified.json).
            var verifiedPath = Path.Combine(root, "downloads", "model-verified.json");
            if (File.Exists(verifiedPath))
            {
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(verifiedPath));
                    var sha = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(
                        doc.RootElement.GetRawText()) is { } map && map.TryGetValue("sha256", out var v) ? v : null;
                    if (sha is not null && weightsSha is null) weightsSha = sha;
                }
                catch (System.Text.Json.JsonException) { /* метаданные не критичны для определения */ }
            }

            // Версия базы — из CMakeLists.txt каталога сборки (project(basalt VERSION x.y.z)).
            string? version = null;
            if (binaryPath is not null)
            {
                var sourceDir = System.IO.Directory.GetParent(System.IO.Directory.GetParent(binaryPath)!.FullName)?.FullName;
                if (sourceDir is not null)
                {
                    var cmake = Path.Combine(sourceDir, "CMakeLists.txt");
                    if (File.Exists(cmake))
                    {
                        var m = Regex.Match(File.ReadAllText(cmake), @"project\(\s*basalt\s+VERSION\s+(\d+\.\d+\.\d+)");
                        if (m.Success) version = m.Groups[1].Value;
                    }
                }
            }

            if (version is null && source is null && binarySha is null) return null;

            // Идентификаторы патчей: серия закреплена; если ревизия сборки совпадает
            // с верхним патчем серии — указываем полную серию.
            var patchIds = source is not null &&
                           string.Equals(source, PinnedPatchSeries.HeadCommit, StringComparison.OrdinalIgnoreCase)
                ? PinnedPatchSeries.PatchIds
                : [];

            // Подтверждение совместимости хранится с хешами конкретного бинарника и весов;
            // при первичном обнаружении приложение подтверждение не выдаёт.
            return new ActiveVersionRecord
            {
                Version = version ?? "—",
                UpstreamRevision = source is not null && string.Equals(source, PinnedPatchSeries.HeadCommit, StringComparison.OrdinalIgnoreCase)
                    ? PinnedPatchSeries.BaseRevision
                    : null,
                BuildRevision = source,
                BinaryPath = binaryPath ?? "",
                BinarySha256 = binarySha,
                WeightsSha256 = weightsSha,
                WeightsPath = weightsPath,
                PatchIds = patchIds,
                VerificationId = null,
                ActivatedAt = DateTimeOffset.Now,
                Activation = "initial_discovery",
                Note = "Определено по рабочему профилю при первом запуске; подтверждение совместимости не выполнялось приложением.",
            };
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    static string? MatchGroup(string text, string pattern)
    {
        var m = Regex.Match(text, pattern);
        return m.Success ? m.Groups[1].Value : null;
    }
}