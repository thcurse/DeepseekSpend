using System.Globalization;
using System.IO;
using System.Numerics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace DeepSeekSpendWidget.Probe.Probe;

internal static class JsonShapeProjector
{
    private const int MaxArrayShapeItems = 3;
    private const int MaxNumericLeaves = 500;
    private const int MaxVisitedNodes = 10_000;
    private const int MaxRecursionDepth = 64;
    private const int MaxObjectShapeProperties = 100;
    private const int MaxSafePropertyNameLength = 128;
    private const int MaxExactDecimalExponentMagnitude = 128;

    private static readonly string[] SensitivePropertyFragments =
    [
        "authorization",
        "accesstoken",
        "refreshtoken",
        "cookie",
        "apikey",
        "password",
        "bearer",
        "secret",
    ];

    internal static JsonShapeProjection Project(JsonElement root)
    {
        var context = new ProjectionContext();
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(
            stream,
            new JsonWriterOptions
            {
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                Indented = true,
            }))
        {
            WriteSanitized(writer, root, "$", context, 0);
        }

        return new JsonShapeProjection(
            Encoding.UTF8.GetString(stream.ToArray()),
            context.NumericLeaves)
        {
            UnsupportedNumericLeaves = context.UnsupportedNumericLeaves,
        };
    }

    private static void WriteSanitized(
        Utf8JsonWriter writer,
        JsonElement element,
        string jsonPath,
        ProjectionContext context,
        int depth)
    {
        if (depth > MaxRecursionDepth || !context.TryVisitNode())
        {
            WriteTruncationValue(writer);
            return;
        }

        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                var propertyCount = 0;
                var usedPropertyNames = new HashSet<string>(StringComparer.Ordinal);
                foreach (var property in element.EnumerateObject())
                {
                    if (propertyCount >= MaxObjectShapeProperties - 1 || !context.HasNodeBudget)
                    {
                        writer.WriteBoolean(
                            MakeUniquePropertyName("redacted_truncated", usedPropertyNames),
                            true);
                        break;
                    }

                    var baseSanitizedName = SanitizePropertyName(property.Name);
                    var isSensitive = baseSanitizedName == "redacted_secret";
                    var sanitizedName = MakeUniquePropertyName(
                        baseSanitizedName,
                        usedPropertyNames);
                    writer.WritePropertyName(sanitizedName);
                    propertyCount++;
                    if (isSensitive)
                    {
                        writer.WriteStringValue("<redacted>");
                        continue;
                    }

                    WriteSanitized(
                        writer,
                        property.Value,
                        $"{jsonPath}.{property.Name}",
                        context,
                        depth + 1);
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
                    {
                        if (!context.HasNodeBudget)
                        {
                            WriteTruncationValue(writer);
                            break;
                        }
                        WriteSanitized(writer, item, itemPath, context, depth + 1);
                    }
                    else
                    {
                        if (!context.CanCollectNumericCandidates || !context.HasNodeBudget)
                            break;
                        CollectNumericLeaves(item, itemPath, context, depth + 1);
                        if (!context.CanCollectNumericCandidates || !context.HasNodeBudget)
                            break;
                    }
                    index++;
                }
                writer.WriteEndArray();
                break;

            case JsonValueKind.Number:
                context.TryAddNumeric(element, jsonPath);
                writer.WriteNumberValue(0);
                break;

            case JsonValueKind.String:
                context.TryAddNumericString(element.GetString(), jsonPath);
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
        ProjectionContext context,
        int depth)
    {
        if (depth > MaxRecursionDepth
            || !context.CanCollectNumericCandidates
            || !context.TryVisitNode())
            return;

        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    if (!context.CanCollectNumericCandidates || !context.HasNodeBudget)
                        break;
                    if (SanitizePropertyName(property.Name) == "redacted_secret")
                    {
                        if (!context.TryVisitNode() || !context.HasNodeBudget)
                            break;
                        continue;
                    }
                    CollectNumericLeaves(
                        property.Value,
                        $"{jsonPath}.{property.Name}",
                        context,
                        depth + 1);
                    if (!context.CanCollectNumericCandidates || !context.HasNodeBudget)
                        break;
                }
                break;

            case JsonValueKind.Array:
                var index = 0;
                foreach (var item in element.EnumerateArray())
                {
                    if (!context.CanCollectNumericCandidates || !context.HasNodeBudget)
                        break;
                    CollectNumericLeaves(item, $"{jsonPath}[{index}]", context, depth + 1);
                    if (!context.CanCollectNumericCandidates || !context.HasNodeBudget)
                        break;
                    index++;
                }
                break;

            case JsonValueKind.Number:
                context.TryAddNumeric(element, jsonPath);
                break;

            case JsonValueKind.String:
                context.TryAddNumericString(element.GetString(), jsonPath);
                break;
        }
    }

    private static void WriteTruncationValue(Utf8JsonWriter writer)
    {
        writer.WriteStartObject();
        writer.WriteBoolean("redacted_truncated", true);
        writer.WriteEndObject();
    }

    private static string SanitizePropertyName(string propertyName)
    {
        var compactName = string.Concat(propertyName.Where(char.IsLetterOrDigit)).ToLowerInvariant();
        if (SensitivePropertyFragments.Any(compactName.Contains))
            return "redacted_secret";

        if (propertyName.Contains('@') || propertyName.Length > MaxSafePropertyNameLength)
            return "{id}";

        return DeepSeekHostPolicy.SanitizeIdentifier(propertyName);
    }

    private static string MakeUniquePropertyName(
        string baseName,
        HashSet<string> usedPropertyNames)
    {
        if (usedPropertyNames.Add(baseName))
            return baseName;

        var suffix = 2;
        while (!usedPropertyNames.Add($"{baseName}_{suffix}"))
            suffix++;
        return $"{baseName}_{suffix}";
    }

    private static bool TryGetExactDecimal(JsonElement element, out decimal value)
    {
        if (!element.TryGetDecimal(out value))
            return false;

        var rawText = element.GetRawText();
        if (rawText.Length > 128
            || !TryParseExactNumber(rawText, out var rawCoefficient, out var rawExponent))
            return false;

        var bits = decimal.GetBits(value);
        var decimalCoefficient = ((BigInteger)(uint)bits[2] << 64)
            | ((BigInteger)(uint)bits[1] << 32)
            | (uint)bits[0];
        if ((bits[3] & int.MinValue) != 0)
            decimalCoefficient = -decimalCoefficient;
        var decimalExponent = -((bits[3] >> 16) & 0x7F);

        if (rawExponent >= decimalExponent)
            rawCoefficient *= BigInteger.Pow(10, rawExponent - decimalExponent);
        else
            decimalCoefficient *= BigInteger.Pow(10, decimalExponent - rawExponent);

        return rawCoefficient == decimalCoefficient;
    }

    private static bool TryGetExactDecimalString(string? rawValue, out decimal value)
    {
        value = default;
        if (string.IsNullOrWhiteSpace(rawValue) || rawValue.Length > 128)
            return false;
        try
        {
            using var document = JsonDocument.Parse(rawValue);
            return document.RootElement.ValueKind == JsonValueKind.Number
                && TryGetExactDecimal(document.RootElement, out value);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryParseExactNumber(
        string rawText,
        out BigInteger coefficient,
        out int exponent)
    {
        coefficient = BigInteger.Zero;
        exponent = 0;

        var exponentIndex = rawText.IndexOfAny(['e', 'E']);
        var mantissa = exponentIndex >= 0 ? rawText[..exponentIndex] : rawText;
        if (exponentIndex >= 0
            && !int.TryParse(
                rawText[(exponentIndex + 1)..],
                NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture,
                out exponent))
            return false;
        if (exponent is < -MaxExactDecimalExponentMagnitude
            or > MaxExactDecimalExponentMagnitude)
            return false;

        var decimalIndex = mantissa.IndexOf('.');
        if (decimalIndex >= 0)
        {
            exponent -= mantissa.Length - decimalIndex - 1;
            mantissa = mantissa.Remove(decimalIndex, 1);
        }

        return BigInteger.TryParse(
            mantissa,
            NumberStyles.AllowLeadingSign,
            CultureInfo.InvariantCulture,
            out coefficient);
    }

    private sealed class ProjectionContext
    {
        internal List<NumericLeaf> NumericLeaves { get; } = [];
        internal List<UnsupportedNumericLeaf> UnsupportedNumericLeaves { get; } = [];
        internal int NumericCandidateCount => NumericLeaves.Count + UnsupportedNumericLeaves.Count;
        internal bool CanCollectNumericCandidates => NumericCandidateCount < MaxNumericLeaves;
        internal bool HasNodeBudget => VisitedNodes < MaxVisitedNodes;
        private int VisitedNodes { get; set; }

        internal bool TryVisitNode()
        {
            if (!HasNodeBudget)
                return false;
            VisitedNodes++;
            return true;
        }

        internal void TryAddNumeric(JsonElement element, string jsonPath)
        {
            if (NumericCandidateCount >= MaxNumericLeaves)
                return;

            if (TryGetExactDecimal(element, out var value))
                NumericLeaves.Add(new NumericLeaf(jsonPath, value));
            else
                UnsupportedNumericLeaves.Add(
                    new UnsupportedNumericLeaf(jsonPath, "Not exactly representable as a decimal."));
        }

        internal void TryAddNumericString(string? rawValue, string jsonPath)
        {
            if (NumericCandidateCount >= MaxNumericLeaves
                || !TryGetExactDecimalString(rawValue, out var value))
                return;
            NumericLeaves.Add(new NumericLeaf(jsonPath, value));
        }
    }
}
