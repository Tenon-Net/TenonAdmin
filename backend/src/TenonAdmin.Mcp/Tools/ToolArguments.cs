using System.Globalization;
using System.Text.Json;
using TenonAdmin.Core;

namespace TenonAdmin.Mcp;

internal static class ToolArguments
{
    private const long MaxSafeInteger = 9_007_199_254_740_991;

    public static readonly object IdSchema = new
    {
        oneOf = new object[]
        {
            new { type = "integer", minimum = 1L, maximum = MaxSafeInteger },
            new { type = "string", pattern = "^[1-9][0-9]{0,18}$" },
        },
    };

    public static object Schema(Dictionary<string, object> properties, params string[] required) =>
        new { type = "object", properties, required, additionalProperties = false };

    public static object IdSchemaFor(string name) => Schema(new() { [name] = IdSchema }, name);

    public static void Validate(JsonElement arguments, params string[] allowed)
    {
        if (arguments.ValueKind == JsonValueKind.Undefined)
            return;
        AdminException.ThrowIf(arguments.ValueKind != JsonValueKind.Object, McpErrors.InvalidArguments);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in arguments.EnumerateObject())
            AdminException.ThrowIf(!allowed.Contains(property.Name) || !seen.Add(property.Name), McpErrors.InvalidArguments);
    }

    public static long ReadId(JsonElement arguments, string name) =>
        ReadOptionalId(arguments, name) ?? throw new AdminException(McpErrors.InvalidArguments);

    public static long? ReadOptionalId(JsonElement arguments, string name)
    {
        if (!TryGet(arguments, name, out var value))
            return null;

        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var numeric)
            && numeric is > 0 and <= MaxSafeInteger)
            return numeric;

        if (value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 and <= 19 } text
            && text[0] != '0' && long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
            && id > 0 && id.ToString(CultureInfo.InvariantCulture) == text)
            return id;

        throw new AdminException(McpErrors.InvalidArguments);
    }

    public static int ReadInt(JsonElement arguments, string name, int defaultValue, int min, int max)
    {
        if (!TryGet(arguments, name, out var value))
            return defaultValue;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var parsed) && parsed >= min && parsed <= max)
            return parsed;
        throw new AdminException(McpErrors.InvalidArguments);
    }

    public static string? ReadText(JsonElement arguments, string name, int maxLength)
    {
        if (!TryGet(arguments, name, out var value))
            return null;
        if (value.ValueKind == JsonValueKind.String &&
            value.GetString() is { } text && !string.IsNullOrWhiteSpace(text) && text.Length <= maxLength)
            return text;
        throw new AdminException(McpErrors.InvalidArguments);
    }

    public static bool? ReadBool(JsonElement arguments, string name)
    {
        if (!TryGet(arguments, name, out var value))
            return null;
        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw new AdminException(McpErrors.InvalidArguments),
        };
    }

    public static object OutputId(long value) =>
        value is >= -MaxSafeInteger and <= MaxSafeInteger
            ? value
            : value.ToString(CultureInfo.InvariantCulture);

    public static object? OutputId(long? value) => value is { } id ? OutputId(id) : null;

    private static bool TryGet(JsonElement arguments, string name, out JsonElement value)
    {
        value = default;
        return arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty(name, out value);
    }
}
