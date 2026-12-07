using System.Globalization;
using System.Text.Json;

namespace QwenLauncher.Core;

public enum HealthVerdict
{
    /// <summary>Ответ соответствует контракту профиля.</summary>
    Ok,
    /// <summary>На порту отвечает чужой сервис или другая модель.</summary>
    IdentityMismatch,
    /// <summary>Модель загружена, но параметры не соответствуют контракту (контекст/Vision).</summary>
    LoadedContractMismatch,
}

/// <summary>
/// Разобранный ответ GET /health. Поля ожидаются: service, model, loaded, loading,
/// percent, max_context, images. Неизвестные поля игнорируются.
/// </summary>
public sealed class HealthSnapshot
{
    public string? Service { get; init; }
    public string? Model { get; init; }
    public bool Loaded { get; init; }
    public bool Loading { get; init; }
    public double? Percent { get; init; }
    public long? MaxContext { get; init; }
    public bool? Images { get; init; }

    public static HealthSnapshot? TryParse(string json, out string? error)
    {
        error = null;
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            error = $"Ответ /health не является корректным JSON: {ex.Message}";
            return null;
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "Ответ /health не является JSON-объектом.";
                return null;
            }

            if (!TryGetString(root, "service", out var service) ||
                !TryGetString(root, "model", out var model) ||
                !TryGetBool(root, "loaded", out var loaded))
            {
                error = "В ответе /health нет обязательных полей service, model или loaded.";
                return null;
            }

            TryGetOptionalDouble(root, "percent", out var percent);
            TryGetOptionalLong(root, "max_context", out var maxContext);
            TryGetOptionalBool(root, "images", out var images);
            TryGetBoolDefaultFalse(root, "loading", out var loading);

            return new HealthSnapshot
            {
                Service = service,
                Model = model,
                Loaded = loaded,
                Loading = loading,
                Percent = percent,
                MaxContext = maxContext,
                Images = images,
            };
        }
    }

    /// <summary>
    /// Сверка с контрактом профиля. Для загруженной модели требуются service=basalt,
    /// точный alias, max_context из профиля и включённое Vision. Во время загрузки
    /// max_context может быть 0, поэтому контракт проверяется только при loaded=true.
    /// </summary>
    public HealthVerdict Verify(BasaltProfile profile)
    {
        if (!string.Equals(Service, BasaltProfile.ExpectedService, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Model, profile.Model, StringComparison.Ordinal))
        {
            return HealthVerdict.IdentityMismatch;
        }

        if (Loaded && (MaxContext != profile.MaxContext || Images != true))
            return HealthVerdict.LoadedContractMismatch;

        return HealthVerdict.Ok;
    }

    /// <summary>Человекочитаемая причина несовпадения для интерфейса.</summary>
    public string DescribeMismatch(BasaltProfile profile)
    {
        var ru = CultureInfo.GetCultureInfo("ru-RU");
        if (!string.Equals(Service, BasaltProfile.ExpectedService, StringComparison.OrdinalIgnoreCase))
        {
            return $"Несовпадение профиля: на порту {profile.Port} отвечает сервис «{Service ?? "—"}», " +
                   $"ожидался «{BasaltProfile.ExpectedService}» ({profile.HarnessAddress}). " +
                   $"Запасные порты не используются — освободите порт {profile.Port}.";
        }

        if (!string.Equals(Model, profile.Model, StringComparison.Ordinal))
        {
            return $"Несовпадение профиля: на порту {profile.Port} находится модель «{Model ?? "—"}», " +
                   $"ожидалась «{profile.Model}».";
        }

        var problems = new List<string>();
        if (MaxContext != profile.MaxContext)
            problems.Add($"контекст {MaxContext?.ToString("N0", ru) ?? "—"} вместо {profile.MaxContext.ToString("N0", ru)}");
        if (Images != true)
            problems.Add("Vision выключен или неизвестен");
        return $"Модель отвечает, но параметры не соответствуют контракту: {string.Join("; ", problems)} (порт {profile.Port}).";
    }

    static bool TryGetString(JsonElement root, string name, out string? value)
    {
        value = null;
        if (root.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String)
        {
            value = el.GetString();
            return true;
        }
        return false;
    }

    static bool TryGetBool(JsonElement root, string name, out bool value)
    {
        value = false;
        if (root.TryGetProperty(name, out var el) &&
            (el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False))
        {
            value = el.GetBoolean();
            return true;
        }
        return false;
    }

    static bool TryGetBoolDefaultFalse(JsonElement root, string name, out bool value)
    {
        value = TryGetBool(root, name, out var v) ? v : false;
        return true;
    }

    static void TryGetOptionalBool(JsonElement root, string name, out bool? value)
    {
        value = null;
        if (root.TryGetProperty(name, out var el))
        {
            if (el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False)
                value = el.GetBoolean();
        }
    }

    static void TryGetOptionalDouble(JsonElement root, string name, out double? value)
    {
        value = null;
        if (root.TryGetProperty(name, out var el) &&
            el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var d))
        {
            value = d;
        }
    }

    static void TryGetOptionalLong(JsonElement root, string name, out long? value)
    {
        value = null;
        if (root.TryGetProperty(name, out var el) &&
            el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out var l))
        {
            value = l;
        }
    }
}
