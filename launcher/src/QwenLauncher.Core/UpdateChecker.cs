using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace QwenLauncher.Core;

public enum UpdateItemState
{
    /// <summary>Всё проверено, действий не требуется.</summary>
    Ok,
    /// <summary>Есть обновление или значимое изменение — см. подробности.</summary>
    Attention,
    /// <summary>Источник не удалось проверить (сеть, лимит API и т.п.).</summary>
    Failed,
}

/// <summary>Один независимый результат проверки обновлений.</summary>
public sealed record UpdateItem(
    string Title,
    UpdateItemState State,
    string Headline,
    string? Detail,
    string? Error,
    string? LinkUrl,
    string? LinkText);

public sealed record UpdateReport(IReadOnlyList<UpdateItem> Items, DateTimeOffset CheckedAt);

/// <summary>Результат одного HTTP-запроса проверки обновлений.</summary>
public sealed record UpdateFetchResult(int StatusCode, string? Body, string? LinkHeader, string? Error)
{
    public bool Succeeded => Error is null && StatusCode is >= 200 and < 300;
}

public delegate Task<UpdateFetchResult> UpdateFetch(Uri uri, CancellationToken ct);

/// <summary>
/// Команда «Проверить обновления»: три независимые проверки по нажатию кнопки.
/// 1) Basalt: локальная метаданные рабочего профиля (сборка и база 0.7.0) против
///    последнего стабильного релиза jesdga95/basalt (GitHub API).
/// 2) NVFP4-пак jesdga/Qwen4-35B-A3B-Basalt: сравнение SHA-256 файла
///    Qwen4-35B-A3B-NVFP4.basalt с локальным эталоном (Hugging Face API).
/// 3) Исходная модель Qwen/Qwen4-35B-A3B: изменение ревизии карточки, токенизатора
///    или конфигурации против изменения весов (публичные SHA-256 .safetensors на
///    двух ревизиях; файлы весов не скачиваются).
/// Команда ничего не устанавливает, не останавливает модель и не меняет адрес,
/// настройки Harness или выбранный рабочий профиль. При недоступности сети или
/// лимите API сообщается, какой источник не удалось проверить.
/// </summary>
public sealed class UpdateChecker : IDisposable
{
    public const string BasaltRepo = "jesdga95/basalt";
    public const string PackRepo = "jesdga/Qwen4-35B-A3B-Basalt";
    public const string PackFileName = "Qwen4-35B-A3B-NVFP4.basalt";
    public const string SourceModelRepo = "Qwen/Qwen4-35B-A3B";

    static readonly HttpClient UpdateHttp = CreateHttp();

    readonly BasaltProfile? _profile;
    readonly UpdateFetch _fetch;
    readonly string? _basaltRootOverride;
    /// <summary>Активная версия из локального указателя (манифест запущенного бинарника).</summary>
    readonly ActiveVersionRecord? _activeVersion;

    public UpdateChecker(BasaltProfile? profile, UpdateFetch? fetch = null,
        string? basaltRootOverride = null, ActiveVersionRecord? activeVersion = null)
    {
        _profile = profile;
        _fetch = fetch ?? DefaultFetchAsync;
        _basaltRootOverride = basaltRootOverride;
        _activeVersion = activeVersion;
    }

    /// <summary>Публичный запрос по умолчанию — используется координатором автообновления.</summary>
    public static Task<UpdateFetchResult> FetchDefault(Uri uri, CancellationToken ct) => DefaultFetchAsync(uri, ct);

    /// <summary>Публичное форматирование даты релиза для интерфейса автообновления.</summary>
    public static string FormatDateText(string? iso) => FormatDate(iso);

    static HttpClient CreateHttp()
    {
        var http = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(15),
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("QwenLauncher/1.0");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        return http;
    }

    // ------------------------------------------------------------------ общая команда

    /// <summary>
    /// Запускает три проверки параллельно. Результат каждой сообщается через
    /// onItem сразу по готовности — окно не блокируется, источники независимы.
    /// </summary>
    public async Task<UpdateReport> CheckAllAsync(CancellationToken ct, Action<UpdateItem>? onItem = null)
    {
        async Task<UpdateItem> RunAsync(string title, Func<Task<UpdateItem>> check)
        {
            UpdateItem item;
            try
            {
                item = await check().ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                item = new UpdateItem(title, UpdateItemState.Failed,
                    "Проверка не завершена", null, ex.Message, null, null);
            }
            onItem?.Invoke(item);
            return item;
        }

        var results = await Task.WhenAll(
            RunAsync("Basalt", () => CheckBasaltAsync(ct)),
            RunAsync("NVFP4-пак", () => CheckPackAsync(ct)),
            RunAsync("Исходная модель", () => CheckSourceModelAsync(ct))
        ).ConfigureAwait(false);

        return new UpdateReport(results, DateTimeOffset.Now);
    }

    // ------------------------------------------------------------------ 1. Basalt

    public async Task<UpdateItem> CheckBasaltAsync(CancellationToken ct)
    {
        const string title = "Basalt";
        var caveat = "Штатный upstream-релиз и наша сборка с SM86 Peer требуют отдельной " +
                     "проверки совместимости; Launcher ничего не устанавливает и рантайм не меняет.";
        var local = _activeVersion;

        // Фактическая версия берётся из манифеста запущенного бинарника (локальный
        // указатель активной версии), а не из догадки по имени папки исходников.
        var localText = local is null || string.IsNullOrWhiteSpace(local.Version) || local.Version == "—"
            ? "Активная версия не определена: манифест активной версии не найден в локальном хранилище Launcher."
            : BuildLocalText(local);

        var uri = new Uri($"https://api.github.com/repos/{BasaltRepo}/releases/latest");
        var raw = await _fetch(uri, ct).ConfigureAwait(false);
        if (!raw.Succeeded)
        {
            return new UpdateItem(title, UpdateItemState.Failed,
                "Последний стабильный релиз не удалось проверить",
                $"{localText} GitHub API ({uri.Host}): {DescribeFetchError(raw)}. {caveat}",
                null,
                $"https://github.com/{BasaltRepo}/releases", "Релизы Basalt на GitHub");
        }

        string tag, htmlUrl, publishedText;
        try
        {
            using var doc = JsonDocument.Parse(raw.Body!);
            var root = doc.RootElement;
            tag = GetString(root, "tag_name") ?? "—";
            htmlUrl = GetString(root, "html_url") ?? $"https://github.com/{BasaltRepo}/releases";
            publishedText = FormatDate(GetString(root, "published_at"));
        }
        catch (JsonException)
        {
            return new UpdateItem(title, UpdateItemState.Failed,
                "Ответ GitHub API не разобран",
                $"{localText} Ожидался JSON релиза GitHub.", null, null, null);
        }

        // Доступный upstream-релиз показывается отдельно от фактической активной версии.
        var upstreamText = $"Upstream-релиз: {tag}" + (publishedText.Length > 0 ? $" от {publishedText}" : "") + ".";

        if (local is null || string.IsNullOrWhiteSpace(local.Version) || local.Version == "—")
        {
            return new UpdateItem(title, UpdateItemState.Attention,
                $"Последний стабильный релиз upstream: {tag}" + (publishedText.Length > 0 ? $" от {publishedText}" : ""),
                $"{localText} {upstreamText} {caveat}",
                null, htmlUrl, $"Релиз {tag} на GitHub");
        }

        var baseTag = $"v{local.Version}";
        var upToDate = string.Equals(tag, baseTag, StringComparison.OrdinalIgnoreCase);

        if (upToDate)
        {
            return new UpdateItem(title, UpdateItemState.Ok,
                $"Basalt актуален: версия {local.Version} совпадает с последним стабильным релизом {tag}",
                $"{localText} {upstreamText} {caveat}",
                null, htmlUrl, $"Релиз {tag} на GitHub");
        }

        return new UpdateItem(title, UpdateItemState.Attention,
            $"Доступен новый стабильный релиз upstream: {tag}" + (publishedText.Length > 0 ? $" от {publishedText}" : ""),
            $"{localText} {upstreamText} {caveat}",
            null, htmlUrl, $"Релиз {tag} на GitHub");
    }

    string BuildLocalText(ActiveVersionRecord local)
    {
        var sb = new StringBuilder();
        sb.Append("Активная версия: Basalt ").Append(local.Version);
        sb.Append(local.BuildRevision is null ? " (ревизия сборки не определена)" : $", сборка {Short(local.BuildRevision)}");
        if (!string.IsNullOrEmpty(local.BinarySha256))
            sb.Append(", бинарник SHA-256 ").Append(Short(local.BinarySha256));
        if (!string.IsNullOrEmpty(local.WeightsSha256))
            sb.Append(", веса SHA-256 ").Append(Short(local.WeightsSha256));
        if (local.PatchIds.Count > 0)
            sb.Append(", патчей в серии: ").Append(local.PatchIds.Count);
        sb.Append(local.VerificationId is null
            ? ". Подтверждение совместимости приложением не выполнялось."
            : $". Подтверждение: {Short(local.VerificationId)} (хранится с хешами бинарника и весов).");
        return sb.ToString();
    }

    /// <summary>Каталог Basalt: значение $Root по умолчанию из штатного скрипта запуска.</summary>
    string? ResolveBasaltRoot()
    {
        if (!string.IsNullOrWhiteSpace(_basaltRootOverride))
            return Directory.Exists(_basaltRootOverride) ? _basaltRootOverride : null;

        var launcherPath = _profile?.LauncherPath;
        if (string.IsNullOrWhiteSpace(launcherPath) || !File.Exists(launcherPath)) return null;

        string text;
        try { text = File.ReadAllText(launcherPath); }
        catch { return null; }

        var match = Regex.Match(text, @"\$Root\s*=\s*['""]([^'""]+)['""]");
        if (!match.Success) return null;

        var root = match.Groups[1].Value.Replace('/', Path.DirectorySeparatorChar);
        return Directory.Exists(root) ? root : null;
    }

    // ------------------------------------------------------------------ 2. NVFP4-пак

    sealed record LocalPackBaseline(string? Sha256, string? Revision, long? Bytes, string? Error);

    public async Task<UpdateItem> CheckPackAsync(CancellationToken ct)
    {
        const string title = "NVFP4-пак";
        var local = ReadLocalPackBaseline();
        var repoUrl = $"https://huggingface.co/{PackRepo}";

        var uri = new Uri($"https://huggingface.co/api/models/{PackRepo}?blobs=true");
        var raw = await _fetch(uri, ct).ConfigureAwait(false);
        if (!raw.Succeeded)
        {
            return new UpdateItem(title, UpdateItemState.Failed,
                "SHA-256 файла пака не удалось сверить",
                $"{DescribeLocalPack(local)} Hugging Face API ({uri.Host}): {DescribeFetchError(raw)}. " +
                "Launcher ничего не скачивает и не устанавливает.",
                null, repoUrl, $"Репозиторий {PackRepo}");
        }

        string remoteRevision;
        string? remoteSha256;
        long? remoteBytes;
        try
        {
            using var doc = JsonDocument.Parse(raw.Body!);
            var root = doc.RootElement;
            remoteRevision = GetString(root, "sha") ?? "—";

            remoteSha256 = null;
            remoteBytes = null;
            if (root.TryGetProperty("siblings", out var siblings) && siblings.ValueKind == JsonValueKind.Array)
            {
                foreach (var sib in siblings.EnumerateArray())
                {
                    if (!string.Equals(GetString(sib, "rfilename"), PackFileName, StringComparison.Ordinal)) continue;
                    remoteBytes = TryGetInt64(sib, "size");
                    remoteSha256 = GetLfsSha256(sib);
                    break;
                }
            }
        }
        catch (JsonException)
        {
            return new UpdateItem(title, UpdateItemState.Failed,
                "Ответ Hugging Face API не разобран",
                $"{DescribeLocalPack(local)} Ожидался JSON метаданных репозитория.",
                null, repoUrl, $"Репозиторий {PackRepo}");
        }

        var versionLink = $"https://huggingface.co/{PackRepo}/tree/{remoteRevision}";

        if (remoteSha256 is null)
        {
            return new UpdateItem(title, UpdateItemState.Failed,
                $"Файл {PackFileName}: публичный SHA-256 не найден в метаданных репозитория",
                $"{DescribeLocalPack(local)} Ревизия репозитория: {Short(remoteRevision)}. " +
                "Сравнить содержимое файла по SHA-256 не удалось.",
                null, versionLink, "Версия репозитория");
        }

        if (local.Sha256 is null)
        {
            return new UpdateItem(title, UpdateItemState.Attention,
                $"Локальный эталон не найден; текущий SHA-256 файла: {Short(remoteSha256)}",
                $"{DescribeLocalPack(local)} Сверить с эталоном не удалось — проверьте downloads/model-verified.json.",
                null, versionLink, "Версия репозитория");
        }

        if (string.Equals(remoteSha256, local.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            var revisionNote = !string.Equals(remoteRevision, local.Revision, StringComparison.Ordinal)
                ? $" Ревизия репозитория изменилась ({Short(local.Revision)} → {Short(remoteRevision)}), " +
                  "но содержимое файла идентично — повторное скачивание не требуется."
                : " Ревизия и содержимое файла совпадают с локальным эталоном.";
            return new UpdateItem(title, UpdateItemState.Ok,
                "Файл пака не изменился (SHA-256 совпадает)",
                $"Локальный SHA-256: {Short(local.Sha256)}. Текущая версия: {Short(remoteSha256)}.{revisionNote}",
                null, versionLink, "Версия репозитория");
        }

        var sizeNote = remoteBytes is not null && local.Bytes is not null && remoteBytes != local.Bytes
            ? $" Размер файла изменился: {local.Bytes.Value:N0} → {remoteBytes.Value:N0} байт."
            : "";
        return new UpdateItem(title, UpdateItemState.Attention,
            $"Доступна новая версия файла {PackFileName} (SHA-256 отличается)",
            $"Локальный SHA-256: {Short(local.Sha256)} (ревизия {Short(local.Revision)}). " +
            $"В репозитории: {Short(remoteSha256)} (ревизия {Short(remoteRevision)}).{sizeNote} " +
            "Launcher не скачивает файлы — обновите пак самостоятельно по ссылке.",
            null, versionLink, "Версия репозитория");
    }

    string DescribeLocalPack(LocalPackBaseline local) => local.Error is not null
        ? $"Локальные метаданные рабочего профиля: не удалось прочитать ({local.Error}). "
        : $"Локальный эталон пака: SHA-256 {Short(local.Sha256)}, ревизия {Short(local.Revision)}.";

    LocalPackBaseline ReadLocalPackBaseline()
    {
        try
        {
            var root = ResolveBasaltRoot();
            if (root is null)
                return new LocalPackBaseline(null, null, null,
                    "каталог Basalt не определён по штатному скрипту запуска (параметр $Root)");

            var path = Path.Combine(root, "downloads", "model-verified.json");
            if (!File.Exists(path))
                return new LocalPackBaseline(null, null, null, $"файл не найден: {path}");

            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var rootEl = doc.RootElement;
            var sha = GetString(rootEl, "sha256");
            var revision = GetString(rootEl, "revision");
            var bytes = TryGetInt64(rootEl, "bytes");
            if (sha is null && revision is null)
                return new LocalPackBaseline(null, null, null, "в файле нет полей sha256/revision");
            return new LocalPackBaseline(sha, revision, bytes, null);
        }
        catch (Exception ex)
        {
            return new LocalPackBaseline(null, null, null, ex.Message);
        }
    }

    // ------------------------------------------------------------------ 3. Исходная модель

    sealed record TreeEntry(string Path, string? Oid, string? Sha256, long? Size);

    public async Task<UpdateItem> CheckSourceModelAsync(CancellationToken ct)
    {
        const string title = "Исходная модель";
        var commitsUrl = $"https://huggingface.co/{SourceModelRepo}/commits/main";

        var infoUri = new Uri($"https://huggingface.co/api/models/{SourceModelRepo}");
        var info = await _fetch(infoUri, ct).ConfigureAwait(false);
        if (!info.Succeeded)
        {
            return new UpdateItem(title, UpdateItemState.Failed,
                "Ревизию исходной модели не удалось проверить",
                $"Hugging Face API ({infoUri.Host}): {DescribeFetchError(info)}. " +
                "Файлы весов не скачивались и скачиваться не будут.",
                null, commitsUrl, "История ревизий");
        }

        string latestRevision;
        string latestDateText;
        try
        {
            using var doc = JsonDocument.Parse(info.Body!);
            latestRevision = GetString(doc.RootElement, "sha") ?? "—";
            latestDateText = TryFormatDate(GetString(doc.RootElement, "lastModified"), out _)
                ? FormatDate(GetString(doc.RootElement, "lastModified"))
                : "";
        }
        catch (JsonException)
        {
            return new UpdateItem(title, UpdateItemState.Failed,
                "Ответ Hugging Face API не разобран",
                "Ожидался JSON метаданных модели.", null, commitsUrl, "История ревизий");
        }

        var commitsUri = new Uri($"https://huggingface.co/api/models/{SourceModelRepo}/commits/main");
        var commits = await _fetch(commitsUri, ct).ConfigureAwait(false);
        if (!commits.Succeeded)
        {
            return new UpdateItem(title, UpdateItemState.Attention,
                $"Проверена только ревизия: {Short(latestRevision)}" + (latestDateText.Length > 0 ? $" от {latestDateText}" : ""),
                $"Hugging Face API: не удалось получить историю ревизий ({DescribeFetchError(commits)}). " +
                "Изменение относительно предыдущей ревизии (карточка, токенизатор, конфигурация, веса) не проверено.",
                null, commitsUrl, "История ревизий");
        }

        List<(string Id, string Title, string Date)> revisions;
        try
        {
            using var doc = JsonDocument.Parse(commits.Body!);
            revisions = [];
            foreach (var el in doc.RootElement.EnumerateArray())
            {
                var id = GetString(el, "id");
                if (id is null) continue;
                revisions.Add((id, GetString(el, "title") ?? "", GetString(el, "date") ?? ""));
                if (revisions.Count >= 2) break;
            }
        }
        catch (JsonException)
        {
            return new UpdateItem(title, UpdateItemState.Attention,
                $"Проверена только ревизия: {Short(latestRevision)}",
                "Историю ревизий не удалось разобрать — сравнение с предыдущей ревизией не выполнено.",
                null, commitsUrl, "История ревизий");
        }

        if (revisions.Count < 2)
        {
            return new UpdateItem(title, UpdateItemState.Ok,
                $"Ревизия {Short(latestRevision)} — предыдущих ревизий нет, сравнивать не с чем",
                "Проверена только ревизия репозитория.", null, commitsUrl, "История ревизий");
        }

        var (latestId, latestTitle, latestDate) = revisions[0];
        var (prevId, prevTitle, prevDate) = revisions[1];

        if (string.Equals(latestId, prevId, StringComparison.Ordinal))
        {
            return new UpdateItem(title, UpdateItemState.Ok,
                $"Изменений нет: ревизия {Short(latestId)}",
                "Последняя ревизия совпадает с предыдущей.", null, commitsUrl, "История ревизий");
        }

        var latestTree = await FetchTreeAsync(SourceModelRepo, latestId, ct).ConfigureAwait(false);
        var prevTree = await FetchTreeAsync(SourceModelRepo, prevId, ct).ConfigureAwait(false);

        if (latestTree.Error is not null || prevTree.Error is not null)
        {
            var why = latestTree.Error ?? prevTree.Error;
            return new UpdateItem(title, UpdateItemState.Attention,
                $"Проверена только ревизия: {Short(latestId)}" + (TryFormatDate(latestDate, out _) ? $" от {FormatDate(latestDate)}" : ""),
                $"Сравнение файлов с предыдущей ревизией {Short(prevId)} не выполнено: {why}. " +
                "Изменение весов по SHA-256 не подтверждено и не опровергнуто.",
                null, commitsUrl, "История ревизий");
        }

        var prevMap = prevTree.Entries.ToDictionary(e => e.Path, StringComparer.Ordinal);
        var latestMap = latestTree.Entries.ToDictionary(e => e.Path, StringComparer.Ordinal);

        var changedPaths = new List<string>();
        var changedDisplay = new List<string>();
        foreach (var (path, latest) in latestMap)
        {
            if (!prevMap.TryGetValue(path, out var prev))
            {
                changedPaths.Add(path);
                changedDisplay.Add($"{path} (добавлен)");
                continue;
            }
            if (!string.Equals(prev.Oid, latest.Oid, StringComparison.Ordinal) ||
                !string.Equals(prev.Sha256, latest.Sha256, StringComparison.Ordinal))
            {
                changedPaths.Add(path);
                changedDisplay.Add(path);
            }
        }
        foreach (var path in prevMap.Keys)
        {
            if (!latestMap.ContainsKey(path))
            {
                changedPaths.Add(path);
                changedDisplay.Add($"{path} (удалён)");
            }
        }

        var weights = changedPaths.Where(p => p.EndsWith(".safetensors", StringComparison.OrdinalIgnoreCase)).ToList();
        var tokenizers = changedPaths.Where(p => !weights.Contains(p) && IsTokenizerFile(p)).ToList();
        var cards = changedPaths.Where(p => !weights.Contains(p) && !tokenizers.Contains(p) && IsCardFile(p)).ToList();
        var others = changedPaths.Where(p => !weights.Contains(p) && !tokenizers.Contains(p) && !cards.Contains(p)).ToList();

        string weightsVerdict;
        if (weights.Count == 0)
        {
            weightsVerdict = $"Веса не изменились: файлы .safetensors между ревизиями {Short(prevId)} и {Short(latestId)} не менялись.";
        }
        else
        {
            // Публичные метаданные SHA-256 весов на двух ревизиях (файлы не скачиваются).
            var differing = new List<string>();
            var unverifiable = new List<string>();
            foreach (var path in weights)
            {
                var prevEntry = prevMap.GetValueOrDefault(path);
                var latestEntry = latestMap.GetValueOrDefault(path);
                if (prevEntry is null || latestEntry is null)
                {
                    // Файл добавлен или удалён — состав весов изменился.
                    differing.Add(path);
                    continue;
                }
                if (prevEntry.Sha256 is null || latestEntry.Sha256 is null)
                {
                    unverifiable.Add(path);
                    continue;
                }
                if (!string.Equals(prevEntry.Sha256, latestEntry.Sha256, StringComparison.OrdinalIgnoreCase))
                    differing.Add(path);
            }

            if (differing.Count > 0)
            {
                weightsVerdict = $"Веса изменились: SHA-256 или состав отличается у файлов — {JoinList(differing)}.";
            }
            else if (unverifiable.Count > 0)
            {
                weightsVerdict = $"Проверена только ревизия: для {unverifiable.Count} файлов весов публичные SHA-256-метаданные недоступны — " +
                                 "изменение весов не подтверждено и не опровергнуто.";
            }
            else
            {
                weightsVerdict = $"Веса не изменились: SHA-256 всех {weights.Count} файлов .safetensors совпадают на ревизиях {Short(prevId)} и {Short(latestId)}.";
            }
        }

        UpdateItemState state;
        string headline;
        if (weights.Count > 0)
        {
            state = UpdateItemState.Attention;
            headline = $"Изменились веса исходной модели (ревизия {Short(latestId)})";
        }
        else if (tokenizers.Count > 0)
        {
            state = UpdateItemState.Attention;
            headline = $"Изменился токенизатор или файлы токенизации (ревизия {Short(latestId)})";
        }
        else if (others.Count > 0)
        {
            state = UpdateItemState.Attention;
            headline = $"Изменились конфигурация или файлы репозитория (ревизия {Short(latestId)})";
        }
        else if (cards.Count > 0)
        {
            state = UpdateItemState.Ok;
            headline = $"Изменилась только карточка модели (ревизия {Short(latestId)})";
        }
        else
        {
            state = UpdateItemState.Ok;
            headline = $"Ревизия изменилась: {Short(latestId)}";
        }

        var detailParts = new List<string>
        {
            $"Последняя ревизия: {Short(latestId)}" +
            (TryFormatDate(latestDate, out var latestDt) ? $" от {latestDt:dd.MM.yyyy HH:mm}" : "") +
            (string.IsNullOrWhiteSpace(latestTitle) ? "" : $" («{latestTitle}»)") +
            $". Предыдущая: {Short(prevId)}" +
            (TryFormatDate(prevDate, out var prevDt) ? $" от {prevDt:dd.MM.yyyy HH:mm}" : "") + ".",
        };
        if (changedDisplay.Count > 0)
        {
            detailParts.Add($"Изменённые файлы: {JoinList(changedDisplay, 6)}.");
            if (cards.Count > 0) detailParts.Add("Карточка модели на веса не влияет.");
        }
        detailParts.Add(weightsVerdict);
        detailParts.Add("Файлы весов не скачивались — использованы только публичные метаданные SHA-256.");

        return new UpdateItem(title, state, headline, string.Join(" ", detailParts),
            null, commitsUrl, "История ревизий");
    }

    static bool IsTokenizerFile(string path) =>
        path.Contains("tokenizer", StringComparison.OrdinalIgnoreCase) ||
        path.Contains("tokenization", StringComparison.OrdinalIgnoreCase) ||
        path.Contains("tiktoken", StringComparison.OrdinalIgnoreCase) ||
        path.Contains("special_tokens", StringComparison.OrdinalIgnoreCase) ||
        path.Contains("vocab", StringComparison.OrdinalIgnoreCase) ||
        path.Contains("merges", StringComparison.OrdinalIgnoreCase);

    static bool IsCardFile(string path) =>
        path.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ||
        path.Equals("LICENSE", StringComparison.OrdinalIgnoreCase);

    sealed record TreeFetchResult(List<TreeEntry> Entries, string? Error);

    /// <summary>Дерево файлов ревизии (recursive), с поддержкой постраничной выдачи.</summary>
    async Task<TreeFetchResult> FetchTreeAsync(string repo, string revision, CancellationToken ct)
    {
        var entries = new List<TreeEntry>();
        var url = $"https://huggingface.co/api/models/{repo}/tree/{revision}?recursive=true";

        for (var page = 0; page < 10; page++)
        {
            var raw = await _fetch(new Uri(url), ct).ConfigureAwait(false);
            if (!raw.Succeeded)
                return new TreeFetchResult(entries, $"HTTP-запрос к API: {DescribeFetchError(raw)}");

            try
            {
                using var doc = JsonDocument.Parse(raw.Body!);
                if (doc.RootElement.ValueKind != JsonValueKind.Array)
                    return new TreeFetchResult(entries, "ожидался JSON-массив файлов");

                foreach (var el in doc.RootElement.EnumerateArray())
                {
                    if (GetString(el, "type") != "file") continue;
                    var path = GetString(el, "path");
                    if (path is null) continue;
                    entries.Add(new TreeEntry(path, GetString(el, "oid"), GetLfsSha256(el), TryGetInt64(el, "size")));
                }
            }
            catch (JsonException)
            {
                return new TreeFetchResult(entries, "ответ API не разобран");
            }

            var next = NextPageUrl(raw.LinkHeader);
            if (next is null) return new TreeFetchResult(entries, null);
            url = next;
        }

        return new TreeFetchResult(entries, null);
    }

    static string? NextPageUrl(string? linkHeader)
    {
        if (string.IsNullOrWhiteSpace(linkHeader)) return null;
        foreach (var part in linkHeader.Split(','))
        {
            var match = Regex.Match(part, "<([^>]+)>[^>]*rel=\"next\"");
            if (match.Success) return match.Groups[1].Value;
        }
        return null;
    }

    // ------------------------------------------------------------------ общие помошники

    static string DescribeFetchError(UpdateFetchResult raw)
    {
        if (raw.StatusCode == 429) return "HTTP 429 — превышен лимит запросов API, повторите позже";
        if (raw.StatusCode == 403) return "HTTP 403 — доступ запрещён или превышен лимит запросов API";
        if (raw.StatusCode == 404) return "HTTP 404 — ресурс не найден";
        if (!string.IsNullOrEmpty(raw.Error)) return raw.Error;
        return $"HTTP {raw.StatusCode}";
    }

    static async Task<UpdateFetchResult> DefaultFetchAsync(Uri uri, CancellationToken ct)
    {
        try
        {
            using var response = await UpdateHttp.GetAsync(uri, ct).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            string? link = null;
            if (response.Headers.TryGetValues("Link", out var values))
                link = string.Join(", ", values);
            return new UpdateFetchResult((int)response.StatusCode, body, link, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new UpdateFetchResult(0, null, null, ex.Message);
        }
    }

    static string? GetString(JsonElement root, string name) =>
        root.ValueKind == JsonValueKind.Object &&
        root.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString()
            : null;



    static long? TryGetInt64(JsonElement root, string name) =>
        root.ValueKind == JsonValueKind.Object &&
        root.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out var value)
            ? value
            : null;

    /// <summary>SHA-256 LFS-файла: API репозитория отдаёт его как lfs.sha256, дерево — как lfs.oid.</summary>
    static string? GetLfsSha256(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("lfs", out var lfs)) return null;
        if (lfs.ValueKind != JsonValueKind.Object) return null;
        return GetString(lfs, "sha256") ?? GetString(lfs, "oid");
    }

    static bool TryFormatDate(string? iso, out DateTimeOffset value)
    {
        value = default;
        if (string.IsNullOrWhiteSpace(iso)) return false;
        return DateTimeOffset.TryParse(iso, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.RoundtripKind, out value);
    }

    static string FormatDate(string? iso) =>
        TryFormatDate(iso, out var value) ? value.ToLocalTime().ToString("dd.MM.yyyy HH:mm") : iso ?? "";

    static string Short(string? sha) => string.IsNullOrEmpty(sha) || sha.Length <= 12 ? sha ?? "—" : sha[..12];

    static string JoinList(IEnumerable<string> items, int max = 4)
    {
        var list = items.ToList();
        var text = string.Join(", ", list.Take(max));
        return list.Count > max ? $"{text} и ещё {list.Count - max}" : text;
    }

    public void Dispose()
    {
        // Общий HttpClient создаётся один раз на приложение и намеренно не освобождается.
    }
}