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
    public void Project_keeps_exact_decimal_strings_in_memory_but_redacts_them_on_disk()
    {
        using var document = JsonDocument.Parse("""
        {
          "balance": "12.83",
          "cost": "0.0105",
          "label": "CNY"
        }
        """);

        var projection = JsonShapeProjector.Project(document.RootElement);

        Assert.Contains(projection.NumericLeaves,
            leaf => leaf.JsonPath == "$.balance" && leaf.Value == 12.83m);
        Assert.Contains(projection.NumericLeaves,
            leaf => leaf.JsonPath == "$.cost" && leaf.Value == 0.0105m);
        Assert.DoesNotContain("12.83", projection.SanitizedJson, StringComparison.Ordinal);
        Assert.DoesNotContain("0.0105", projection.SanitizedJson, StringComparison.Ordinal);
        Assert.Contains("\"balance\": \"<redacted>\"", projection.SanitizedJson);
        Assert.DoesNotContain(projection.NumericLeaves, leaf => leaf.JsonPath == "$.label");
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

    [Fact]
    public void Project_sanitizes_property_names_that_contain_email_addresses()
    {
        using var document = JsonDocument.Parse("""
        {"owner+billing@example.com":123}
        """);

        var projection = JsonShapeProjector.Project(document.RootElement);

        Assert.DoesNotContain("owner+billing@example.com", projection.SanitizedJson, StringComparison.Ordinal);
        Assert.Contains("\"{id}\": 0", projection.SanitizedJson, StringComparison.Ordinal);
    }

    [Fact]
    public void Project_sanitizes_overlong_property_names()
    {
        var propertyName = new string('a', 129) + "!";
        var json = JsonSerializer.Serialize(new Dictionary<string, int> { [propertyName] = 456 });
        using var document = JsonDocument.Parse(json);

        var projection = JsonShapeProjector.Project(document.RootElement);

        Assert.DoesNotContain(propertyName, projection.SanitizedJson, StringComparison.Ordinal);
        Assert.Contains("\"{id}\": 0", projection.SanitizedJson, StringComparison.Ordinal);
    }

    [Fact]
    public void Project_recognizes_camel_case_sensitive_property_names()
    {
        using var document = JsonDocument.Parse("""
        {"accessToken":"access-value","apiKey":"api-value"}
        """);

        var projection = JsonShapeProjector.Project(document.RootElement);

        Assert.DoesNotContain("accessToken", projection.SanitizedJson, StringComparison.Ordinal);
        Assert.DoesNotContain("apiKey", projection.SanitizedJson, StringComparison.Ordinal);
        Assert.DoesNotContain("access-value", projection.SanitizedJson, StringComparison.Ordinal);
        Assert.DoesNotContain("api-value", projection.SanitizedJson, StringComparison.Ordinal);
        using var sanitized = JsonDocument.Parse(projection.SanitizedJson);
        Assert.Equal(
            2,
            sanitized.RootElement.EnumerateObject()
                .Count(property => property.Name.StartsWith("redacted_secret", StringComparison.Ordinal)));
    }

    [Fact]
    public void Project_tracks_numbers_that_decimal_cannot_represent_exactly()
    {
        using var document = JsonDocument.Parse("""
        {
          "too_large": 1e100,
          "too_small": 1e-100,
          "too_precise": 0.12345678901234567890123456789
        }
        """);

        var projection = JsonShapeProjector.Project(document.RootElement);

        Assert.Empty(projection.NumericLeaves);
        Assert.Collection(
            projection.UnsupportedNumericLeaves.OrderBy(x => x.JsonPath),
            leaf =>
            {
                Assert.Equal("$.too_large", leaf.JsonPath);
                Assert.NotEmpty(leaf.Reason);
            },
            leaf =>
            {
                Assert.Equal("$.too_precise", leaf.JsonPath);
                Assert.NotEmpty(leaf.Reason);
            },
            leaf =>
            {
                Assert.Equal("$.too_small", leaf.JsonPath);
                Assert.NotEmpty(leaf.Reason);
            });
        Assert.DoesNotContain("1e100", projection.SanitizedJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("1e-100", projection.SanitizedJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("12345678901234567890123456789", projection.SanitizedJson, StringComparison.Ordinal);
    }

    [Fact]
    public void Project_rejects_extreme_exponents_without_normalizing_them()
    {
        using var document = JsonDocument.Parse("""
        {"value":0e-2147483648}
        """);

        var projection = JsonShapeProjector.Project(document.RootElement);

        Assert.Empty(projection.NumericLeaves);
        Assert.Single(projection.UnsupportedNumericLeaves);
    }

    [Fact]
    public void Project_limits_wide_objects_and_writes_a_safe_truncation_marker()
    {
        var values = Enumerable.Range(0, 150).ToDictionary(index => $"field_{index}", index => index);
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(values));

        var projection = JsonShapeProjector.Project(document.RootElement);

        using var sanitized = JsonDocument.Parse(projection.SanitizedJson);
        var properties = sanitized.RootElement.EnumerateObject().ToArray();
        Assert.True(properties.Length <= 100);
        Assert.Contains(properties, property => property.Name == "redacted_truncated");
    }

    [Fact]
    public void Project_limits_recursion_depth_and_keeps_valid_json()
    {
        var json = string.Concat(Enumerable.Repeat("{\"next\":", 70))
            + "1"
            + new string('}', 70);
        using var document = JsonDocument.Parse(
            json,
            new JsonDocumentOptions { MaxDepth = 128 });

        var projection = JsonShapeProjector.Project(document.RootElement);

        using var sanitized = JsonDocument.Parse(
            projection.SanitizedJson,
            new JsonDocumentOptions { MaxDepth = 128 });
        Assert.Contains("\"redacted_truncated\"", projection.SanitizedJson, StringComparison.Ordinal);
    }

    [Fact]
    public void Project_limits_the_combined_numeric_candidate_count()
    {
        var json = "[" + string.Join(',', Enumerable.Range(0, 600)) + "]";
        using var document = JsonDocument.Parse(json);

        var projection = JsonShapeProjector.Project(document.RootElement);

        Assert.Equal(
            500,
            projection.NumericLeaves.Count + projection.UnsupportedNumericLeaves.Count);
    }

    [Fact]
    public void Project_stops_hidden_array_scanning_at_the_node_budget()
    {
        var json = "[" + string.Join(',', Enumerable.Repeat("\"x\"", 10_001)) + ",42]";
        using var document = JsonDocument.Parse(json);

        var projection = JsonShapeProjector.Project(document.RootElement);

        Assert.Empty(projection.NumericLeaves);
        Assert.Empty(projection.UnsupportedNumericLeaves);
    }

    [Fact]
    public void Project_counts_skipped_secret_values_against_the_node_budget()
    {
        var hiddenSecrets = string.Join(
            ',',
            Enumerable.Range(0, 10_001).Select(index => $"\"secret_{index}\":0"));
        var json = $"[0,0,0,{{{hiddenSecrets}}},42]";
        using var document = JsonDocument.Parse(json);

        var projection = JsonShapeProjector.Project(document.RootElement);

        Assert.DoesNotContain(
            projection.NumericLeaves,
            leaf => leaf.JsonPath == "$[4]" && leaf.Value == 42m);
    }

    [Fact]
    public void Project_makes_colliding_sensitive_property_names_unique()
    {
        using var document = JsonDocument.Parse("""
        {"access_token":"first-secret","refresh_token":"second-secret"}
        """);

        var projection = JsonShapeProjector.Project(document.RootElement);

        using var sanitized = JsonDocument.Parse(projection.SanitizedJson);
        var properties = sanitized.RootElement.EnumerateObject().ToArray();
        Assert.Equal(["redacted_secret", "redacted_secret_2"], properties.Select(x => x.Name));
        Assert.All(properties, property => Assert.Equal("<redacted>", property.Value.GetString()));
        Assert.Equal(properties.Length, properties.Select(x => x.Name).Distinct().Count());
    }

    [Fact]
    public void Project_makes_colliding_dynamic_property_names_unique()
    {
        using var document = JsonDocument.Parse("""
        {"first@example.com":1,"second@example.com":2}
        """);

        var projection = JsonShapeProjector.Project(document.RootElement);

        using var sanitized = JsonDocument.Parse(projection.SanitizedJson);
        var names = sanitized.RootElement.EnumerateObject().Select(x => x.Name).ToArray();
        Assert.Equal(["{id}", "{id}_2"], names);
        Assert.Equal(names.Length, names.Distinct().Count());
    }
}
