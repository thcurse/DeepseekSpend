using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace DeepSeekSpendWidget.Probe.Probe;

internal static class JsonShapeProjector
{
    private const int MaxArrayShapeItems = 3;
    private const int MaxNumericLeaves = 500;

    private static readonly string[] SensitivePropertyFragments =
    [
        "authorization",
        "access_token",
        "refresh_token",
        "cookie",
        "api_key",
        "password",
        "bearer",
        "secret",
    ];

    internal static JsonShapeProjection Project(JsonElement root)
    {
        var numericLeaves = new List<NumericLeaf>();
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(
            stream,
            new JsonWriterOptions
            {
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                Indented = true,
            }))
        {
            WriteSanitized(writer, root, "$", numericLeaves);
        }

        return new JsonShapeProjection(
            Encoding.UTF8.GetString(stream.ToArray()),
            numericLeaves);
    }

    private static void WriteSanitized(
        Utf8JsonWriter writer,
        JsonElement element,
        string jsonPath,
        List<NumericLeaf> numericLeaves)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in element.EnumerateObject())
                {
                    var sanitizedName = SanitizePropertyName(property.Name);
                    writer.WritePropertyName(sanitizedName);
                    if (sanitizedName == "redacted_secret")
                    {
                        writer.WriteStringValue("<redacted>");
                        continue;
                    }

                    WriteSanitized(
                        writer,
                        property.Value,
                        $"{jsonPath}.{property.Name}",
                        numericLeaves);
                }
                writer.WriteEndObject();
                break;

            case JsonValueKind.Array:
                writer.WriteStartArray();
                var index = 0;
                foreach (var item in element.EnumerateArray())
                {
                    var itemPath = $"{jsonPath}[{index}]";
                    if (index < MaxArrayShapeItems)
                        WriteSanitized(writer, item, itemPath, numericLeaves);
                    else
                        CollectNumericLeaves(item, itemPath, numericLeaves);
                    index++;
                }
                writer.WriteEndArray();
                break;

            case JsonValueKind.Number:
                if (numericLeaves.Count < MaxNumericLeaves
                    && element.TryGetDecimal(out var value))
                    numericLeaves.Add(new NumericLeaf(jsonPath, value));
                writer.WriteNumberValue(0);
                break;

            case JsonValueKind.String:
                writer.WriteStringValue("<redacted>");
                break;

            case JsonValueKind.True:
            case JsonValueKind.False:
                writer.WriteBooleanValue(false);
                break;

            default:
                writer.WriteNullValue();
                break;
        }
    }

    private static void CollectNumericLeaves(
        JsonElement element,
        string jsonPath,
        List<NumericLeaf> numericLeaves)
    {
        if (numericLeaves.Count >= MaxNumericLeaves)
            return;

        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    if (SanitizePropertyName(property.Name) == "redacted_secret")
                        continue;
                    CollectNumericLeaves(
                        property.Value,
                        $"{jsonPath}.{property.Name}",
                        numericLeaves);
                }
                break;

            case JsonValueKind.Array:
                var index = 0;
                foreach (var item in element.EnumerateArray())
                {
                    CollectNumericLeaves(item, $"{jsonPath}[{index}]", numericLeaves);
                    index++;
                }
                break;

            case JsonValueKind.Number:
                if (element.TryGetDecimal(out var value))
                    numericLeaves.Add(new NumericLeaf(jsonPath, value));
                break;
        }
    }

    private static string SanitizePropertyName(string propertyName)
    {
        var normalizedName = propertyName.Replace('-', '_').ToLowerInvariant();
        if (SensitivePropertyFragments.Any(normalizedName.Contains))
            return "redacted_secret";

        return DeepSeekHostPolicy.SanitizeIdentifier(propertyName);
    }
}
