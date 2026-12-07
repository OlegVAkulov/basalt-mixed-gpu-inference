using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace QwenLauncher.Core;

/// <summary>Один патч закреплённой серии Qwen4 Peer SM86.</summary>
/// <param name="AppliedCommit">Полный SHA коммита применённого патча в нашей серии.</param>
/// <param name="UpstreamRef">Короткий SHA соответствующего диапазона upstream (для сверки).</param>
/// <param name="Title">Заголовок патча.</param>
public sealed record PinnedPatch(string AppliedCommit, string UpstreamRef, string Title);

/// <summary>
/// Закреплённая серия из четырёх патчей Qwen4 Peer SM86 поверх базовой ревизии
/// upstream 0.7.1. Источник: локальный репозиторий исходников движка
/// (ветка lab/qwen4-peer-071-20261207, диапазон патчей зафиксирован в
/// peer-patch-range-diff.txt). Серия применяется при подготовке кандидата;
/// официальный Windows-бинарник upstream не заменяет нашу Peer-сборку.
/// </summary>
public static class PinnedPatchSeries
{
    /// <summary>Базовая ревизия upstream (тег v0.7.1), на которой стоит серия.</summary>
    public const string BaseRevision = "7f065b409ba365db6a44ad12d9b7e2fac203439d";

    public static readonly IReadOnlyList<PinnedPatch> Patches =
    [
        new("a36e1f15e4d62705ee27ae71c1fbcdb6071ee983", "c3b52027",
            "Stage SM86 MMQ parity at the Qwen4 NVFP4 geometry"),
        new("d5ceb36558abb7f6ae744fd7807cf11eee10e308", "6575889d",
            "Gate the Qwen4 expert-only Ampere peer by pack geometry"),
        new("5a26a92621a47989b3f422ce075941513d0d174e", "46048c4c",
            "peer: combine mapped input and plan staging for one-row decode"),
        new("c52a2e0dceb880f253afda933092351ff69b75ad", "e6d152d6",
            "Copy only live route ranges for one-row Ampere Peer decode"),
    ];

    /// <summary>Ревизия сборки верхнего патча серии (пропатченный Basalt 0.7.1).</summary>
    public static string HeadCommit => Patches[^1].AppliedCommit;

    public static string[] PatchIds => [.. Patches.Select(p => p.AppliedCommit)];

    /// <summary>
    /// Хеш входов серии: используется для дедупликации релизов — тот же релиз
    /// обрабатывается один раз, пока входы (патчи, веса, параметры) не изменятся.
    /// </summary>
    public static string InputsHash
    {
        get
        {
            var sb = new StringBuilder();
            foreach (var p in Patches) sb.Append(p.AppliedCommit).Append(':').Append(p.UpstreamRef).Append(':').Append(p.Title).Append('\n');
            sb.Append(BaseRevision);
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()))).ToLowerInvariant();
        }
    }
}

/// <summary>
/// Манифест кандидата на обновление движка. Обязательные поля: upstream-ревизия,
/// ревизия сборки, идентификаторы патчей, SHA-256 бинарника, SHA-256 весов и
/// идентификатор проверки. Формат совместим с candidate.json экспериментов.
/// </summary>
public sealed class CandidateManifest
{
    public const int CurrentFormatVersion = 1;

    [JsonPropertyName("format_version")] public int FormatVersion { get; init; } = CurrentFormatVersion;

    /// <summary>Версия движка кандидата, например «0.7.1».</summary>
    [JsonPropertyName("version")] public string Version { get; init; } = "";

    /// <summary>Активация только после успешной проверки и отдельного действия владельца.</summary>
    [JsonPropertyName("approved_for_activation")] public bool ApprovedForActivation { get; init; }

    /// <summary>Идентификатор проверки (эксперимента); хранится вместе с хешами бинарника и весов.</summary>
    [JsonPropertyName("experiment_id")] public string ExperimentId { get; init; } = "";

    /// <summary>Upstream-ревизия (точный коммит стабильного тега).</summary>
    [JsonPropertyName("upstream_revision")] public string UpstreamRevision { get; init; } = "";

    /// <summary>Ревизия нашей сборки (применение закреплённой серии патчей).</summary>
    [JsonPropertyName("source_revision")] public string SourceRevision { get; init; } = "";

    [JsonPropertyName("binary_path")] public string BinaryPath { get; init; } = "";
    [JsonPropertyName("binary_sha256")] public string BinarySha256 { get; init; } = "";
    [JsonPropertyName("weights_sha256")] public string WeightsSha256 { get; init; } = "";

    /// <summary>Идентификаторы патчей закреплённой серии (полные SHA).</summary>
    [JsonPropertyName("patch_ids")] public IReadOnlyList<string> PatchIds { get; init; } = [];

    /// <summary>Полный состав серии для проверки: применённый коммит, ref upstream, заголовок.</summary>
    [JsonPropertyName("patch_series")] public IReadOnlyList<PinnedPatch>? PatchSeries { get; init; }

    /// <summary>Параметры контрольного запуска движка (alias, gpu, max-context, kv, vision, spec и т.д.).</summary>
    [JsonPropertyName("profile")] public IReadOnlyDictionary<string, string>? Profile { get; init; }

    /// <summary>Идентификаторы публичной проверки (github/dataset/space и число файлов).</summary>
    [JsonPropertyName("results")] public IReadOnlyDictionary<string, string>? Results { get; init; }

    [JsonPropertyName("reason")] public string? Reason { get; init; }

    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public static CandidateManifest? FromJson(string json)
    {
        try { return JsonSerializer.Deserialize<CandidateManifest>(json, JsonOptions); }
        catch (JsonException) { return null; }
    }
}

/// <summary>
/// Запись активной версии. Хранится в отдельном указателе active-version.json и
/// переключается атомарно; содержит все хеши конкретного бинарника и весов,
/// с которыми хранится подтверждение совместимости.
/// </summary>
public sealed class ActiveVersionRecord
{
    [JsonPropertyName("version")] public string Version { get; init; } = "";
    [JsonPropertyName("upstream_revision")] public string? UpstreamRevision { get; init; }
    [JsonPropertyName("build_revision")] public string? BuildRevision { get; init; }
    [JsonPropertyName("binary_path")] public string BinaryPath { get; init; } = "";
    [JsonPropertyName("binary_sha256")] public string? BinarySha256 { get; init; }
    [JsonPropertyName("weights_sha256")] public string? WeightsSha256 { get; init; }
    [JsonPropertyName("weights_path")] public string? WeightsPath { get; init; }
    [JsonPropertyName("patch_ids")] public IReadOnlyList<string> PatchIds { get; init; } = [];
    [JsonPropertyName("verification_id")] public string? VerificationId { get; init; }
    [JsonPropertyName("manifest_path")] public string? ManifestPath { get; init; }

    [JsonPropertyName("activated_at")] public DateTimeOffset ActivatedAt { get; init; } = DateTimeOffset.Now;

    /// <summary>
    /// Способ активации: owner_manual (явное разрешение владельца),
    /// auto_verified (автообновление после успешной проверки),
    /// initial_discovery (первичное определение по рабочему профилю),
    /// rollback (возврат предыдущей версии).
    /// </summary>
    [JsonPropertyName("activation")] public string Activation { get; init; } = "";

    [JsonPropertyName("note")] public string? Note { get; init; }

    /// <summary>Параметры контрольного запуска (передаются сценарию переключения).</summary>
    [JsonPropertyName("engine_flags")] public IReadOnlyDictionary<string, string>? EngineFlags { get; init; }

    public static readonly JsonSerializerOptions JsonOptions = CandidateManifest.JsonOptions;

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public static ActiveVersionRecord? FromJson(string json)
    {
        try { return JsonSerializer.Deserialize<ActiveVersionRecord>(json, JsonOptions); }
        catch (JsonException) { return null; }
    }
}

/// <summary>Указатель активной версии: атомарно переключается при применении и откате.</summary>
public sealed class ActiveVersionPointer
{
    [JsonPropertyName("format_version")] public int FormatVersion { get; init; } = 1;
    [JsonPropertyName("active")] public ActiveVersionRecord? Active { get; init; }
    [JsonPropertyName("previous")] public ActiveVersionRecord? Previous { get; init; }
    [JsonPropertyName("updated_at")] public DateTimeOffset UpdatedAt { get; init; } = DateTimeOffset.Now;

    public static readonly JsonSerializerOptions JsonOptions = ActiveVersionRecord.JsonOptions;

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public static ActiveVersionPointer? FromJson(string json)
    {
        try { return JsonSerializer.Deserialize<ActiveVersionPointer>(json, JsonOptions); }
        catch (JsonException) { return null; }
    }
}