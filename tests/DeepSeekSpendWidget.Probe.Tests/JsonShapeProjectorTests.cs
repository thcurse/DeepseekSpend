using System.Text.Json;
using DeepSeekSpendWidget.Probe.Probe;

namespace DeepSeekSpendWidget.Probe.Tests;

public sealed class JsonShapeProjectorTests
{
    [Fact]
    public void Project_keeps_numeric_leaves_in_memory_but_removes_values_from_fixture()
    {
        using var document = JsonDocument.Parse("""
        {
          "access_token": "secret-value",
          "data": {
            "today_cost": 1.38,
            "input_tokens": 92480,
            "output_tokens": 36160,
            "total_tokens": 128640,
            "enabled": true
          }
        }
        """);

        var projection = JsonShapeProjector.Project(document.RootElement);

        Assert.Contains(projection.NumericLeaves, x => x.JsonPath == "$.data.today_cost" && x.Value == 1.38m);
        Assert.Contains(projection.NumericLeaves, x => x.JsonPath == "$.data.total_tokens" && x.Value == 128640m);
        Assert.DoesNotContain("secret-value", projection.SanitizedJson, StringComparison.Ordinal);
        Assert.DoesNotContain("access_token", projection.SanitizedJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("128640", projection.SanitizedJson, StringComparison.Ordinal);
        Assert.Contains("\"redacted_secret\": \"<redacted>\"", projection.SanitizedJson, StringComparison.Ordinal);
        Assert.Contains("\"total_tokens\": 0", projection.SanitizedJson, StringComparison.Ordinal);
    }

    [Fact]
    public void Project_limits_array_shape_to_three_items()
    {
        using var document = JsonDocument.Parse("[1,2,3,4,5]");

        var projection = JsonShapeProjector.Project(document.RootElement);

        using var sanitized = JsonDocument.Parse(projection.SanitizedJson);
        Assert.Equal(3, sanitized.RootElement.GetArrayLength());
        Assert.Equal(5, projection.NumericLeaves.Count);
    }
}
