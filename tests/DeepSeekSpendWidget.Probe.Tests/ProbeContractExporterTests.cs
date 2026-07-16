using DeepSeekSpendWidget.Probe.Probe;

namespace DeepSeekSpendWidget.Probe.Tests;

public sealed class ProbeContractExporterTests
{
    [Fact]
    public async Task ExportAsync_writes_only_safe_paths_and_zeroed_fixtures()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var (candidates, assignments) = CreateExportData();
            var verdict = new ProbeVerdict(
                SessionRestored: true,
                PortalNumbersMatched: true,
                ConfirmedAt: new DateTimeOffset(2026, 7, 16, 8, 30, 0, TimeSpan.Zero));

            await ProbeContractExporter.ExportAsync(root, candidates, assignments, verdict);

            var contract = await File.ReadAllTextAsync(
                Path.Combine(root, "contract.json"),
                TestContext.Current.CancellationToken);
            var fixtures = await ReadFixtureTextAsync(root);

            Assert.Contains("TodayTotalTokens", contract);
            Assert.DoesNotContain("128640", contract);
            Assert.DoesNotContain("128640", fixtures);
            Assert.Contains("\"total_tokens\": 0", fixtures);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ExportAsync_rejects_inconsistent_token_arithmetic()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var (candidates, assignments) = CreateExportData(10, 20, 31);
            var verdict = new ProbeVerdict(true, true, DateTimeOffset.UtcNow);

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(
                () => ProbeContractExporter.ExportAsync(root, candidates, assignments, verdict));

            Assert.Contains("input + output", exception.Message);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ExportAsync_rejects_unsafe_identifier_json_paths()
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var (candidates, assignments) = CreateExportData();
            assignments[0] = assignments[0] with
            {
                JsonPath = "$.accounts.3f14a950-72e6-4d32-a202-2d20f0c13f66.balance",
            };
            var verdict = new ProbeVerdict(true, true, DateTimeOffset.UtcNow);

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(
                () => ProbeContractExporter.ExportAsync(root, candidates, assignments, verdict));

            Assert.Contains("unsafe JSON path", exception.Message);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("$.my_cookie.value")]
    [InlineData("$.api_key_backup")]
    public async Task ExportAsync_rejects_sensitive_json_path_fragments(string jsonPath)
    {
        var root = CreateTemporaryDirectory();
        try
        {
            var (candidates, assignments) = CreateExportData();
            assignments[0] = assignments[0] with { JsonPath = jsonPath };
            var verdict = new ProbeVerdict(true, true, DateTimeOffset.UtcNow);

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(
                () => ProbeContractExporter.ExportAsync(root, candidates, assignments, verdict));

            Assert.Contains("unsafe JSON path", exception.Message);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static (List<ResponseCandidate> Candidates, List<MetricAssignment> Assignments)
        CreateExportData(
            decimal inputTokens = 92_480,
            decimal outputTokens = 36_160,
            decimal totalTokens = 128_640)
    {
        var definitions = new[]
        {
            new CandidateDefinition("/api/balance", "$.balance", 86.42m, "{\"balance\":0}"),
            new CandidateDefinition("/api/cost", "$.today", 1.38m, "{\"today\":0}"),
            new CandidateDefinition("/api/cost", "$.month", 26.75m, "{\"month\":0}"),
            new CandidateDefinition(
                "/api/tokens",
                "$.input_tokens",
                inputTokens,
                "{\"input_tokens\":0,\"output_tokens\":0,\"total_tokens\":0}"),
            new CandidateDefinition(
                "/api/tokens",
                "$.output_tokens",
                outputTokens,
                "{\"input_tokens\":0,\"output_tokens\":0,\"total_tokens\":0}"),
            new CandidateDefinition(
                "/api/tokens",
                "$.total_tokens",
                totalTokens,
                "{\"input_tokens\":0,\"output_tokens\":0,\"total_tokens\":0}"),
        };

        var candidates = definitions.Select(definition => new ResponseCandidate(
            Guid.NewGuid(),
            "GET",
            definition.Endpoint,
            200,
            "application/json",
            DateTimeOffset.UtcNow,
            new JsonShapeProjection(
                definition.Fixture,
                [new NumericLeaf(definition.JsonPath, definition.Value)])))
            .ToList();
        var assignments = Enum.GetValues<ProbeMetric>()
            .Select((metric, index) => new MetricAssignment(
                metric,
                candidates[index].Id,
                candidates[index].EndpointPath,
                definitions[index].JsonPath))
            .ToList();

        return (candidates, assignments);
    }

    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), $"deepseek-probe-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static async Task<string> ReadFixtureTextAsync(string root)
    {
        var fixturePaths = Directory.GetFiles(Path.Combine(root, "fixtures"), "*.json");
        var fixtures = await Task.WhenAll(fixturePaths.Select(
            path => File.ReadAllTextAsync(path, TestContext.Current.CancellationToken)));
        return string.Join(Environment.NewLine, fixtures);
    }

    private sealed record CandidateDefinition(
        string Endpoint,
        string JsonPath,
        decimal Value,
        string Fixture);
}
