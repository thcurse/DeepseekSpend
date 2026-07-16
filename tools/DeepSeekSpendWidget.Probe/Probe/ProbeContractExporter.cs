using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeepSeekSpendWidget.Probe.Probe;

internal static class ProbeContractExporter
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private static readonly HashSet<string> ForbiddenJsonPathSegments = new(
        StringComparer.Ordinal)
    {
        "authorization",
        "access_token",
        "refresh_token",
        "cookie",
        "api_key",
        "password",
        "bearer",
        "secret",
    };

    internal static async Task ExportAsync(
        string outputDirectory,
        IReadOnlyList<ResponseCandidate> candidates,
        IReadOnlyList<MetricAssignment> assignments,
        ProbeVerdict verdict)
    {
        if (!verdict.SessionRestored || !verdict.PortalNumbersMatched)
        {
            throw new InvalidOperationException(
                "The probe verdict must confirm session restoration and portal number matching.");
        }

        var metrics = Enum.GetValues<ProbeMetric>();
        if (assignments.Count != metrics.Length
            || assignments.Select(assignment => assignment.Metric).Distinct().Count() != metrics.Length
            || metrics.Any(metric => assignments.All(assignment => assignment.Metric != metric)))
        {
            throw new InvalidOperationException(
                "All six metrics must be assigned exactly once.");
        }

        var assignmentsByMetric = assignments.ToDictionary(assignment => assignment.Metric);
        foreach (var assignment in assignments)
            EnsureSafeJsonPath(assignment.JsonPath);

        var inputTokens = ValueOf(
            assignmentsByMetric[ProbeMetric.TodayInputTokens],
            candidates);
        var outputTokens = ValueOf(
            assignmentsByMetric[ProbeMetric.TodayOutputTokens],
            candidates);
        var totalTokens = ValueOf(
            assignmentsByMetric[ProbeMetric.TodayTotalTokens],
            candidates);
        if (inputTokens + outputTokens != totalTokens)
        {
            throw new InvalidOperationException(
                "Observed Token values must satisfy input + output = total.");
        }

        var orderedAssignments = assignments.OrderBy(assignment => assignment.Metric).ToArray();
        var safeAssignments = orderedAssignments.Select(assignment => new
        {
            metric = assignment.Metric,
            endpoint = assignment.EndpointPath,
            jsonPath = assignment.JsonPath,
        }).ToArray();
        var contract = new
        {
            version = 1,
            billingTimeZone = "Asia/Shanghai",
            metrics = safeAssignments,
        };

        var referencedCandidates = orderedAssignments
            .Select(assignment => assignment.CandidateId)
            .Distinct()
            .Select(candidateId => candidates.Single(candidate => candidate.Id == candidateId))
            .ToArray();
        var fixtures = referencedCandidates.Select(candidate => new
        {
            endpoint = candidate.EndpointPath,
            method = candidate.Method,
            statusCode = candidate.StatusCode,
            contentType = candidate.ContentType,
            shape = JsonSerializer.Deserialize<JsonElement>(candidate.Projection.SanitizedJson),
        }).ToArray();
        var safeVerdict = new
        {
            verdict.SessionRestored,
            verdict.PortalNumbersMatched,
            TokenArithmeticMatched = true,
            verdict.ConfirmedAt,
        };

        var fixturesDirectory = Path.Combine(outputDirectory, "fixtures");
        Directory.CreateDirectory(fixturesDirectory);
        await WriteJsonAsync(Path.Combine(outputDirectory, "contract.json"), contract);
        for (var index = 0; index < fixtures.Length; index++)
        {
            await WriteJsonAsync(
                Path.Combine(fixturesDirectory, $"response-{index + 1:00}.json"),
                fixtures[index]);
        }
        await WriteJsonAsync(Path.Combine(outputDirectory, "verdict.json"), safeVerdict);
    }

    private static decimal ValueOf(
        MetricAssignment assignment,
        IReadOnlyList<ResponseCandidate> candidates)
    {
        var candidate = candidates.Single(candidate => candidate.Id == assignment.CandidateId);
        return candidate.Projection.NumericLeaves
            .Single(leaf => leaf.JsonPath == assignment.JsonPath)
            .Value;
    }

    private static void EnsureSafeJsonPath(string jsonPath)
    {
        var normalizedPath = jsonPath.Replace('-', '_').ToLowerInvariant();
        var segments = normalizedPath.Split(
            ['.', '[', ']'],
            StringSplitOptions.RemoveEmptyEntries);
        if (segments.Any(segment => ForbiddenJsonPathSegments.Contains(segment))
            || segments.Any(segment => DeepSeekHostPolicy.SanitizeIdentifier(segment) != segment))
        {
            throw new InvalidOperationException(
                "Metric assignment contains an unsafe JSON path.");
        }
    }

    private static Task WriteJsonAsync<T>(string path, T value)
    {
        return File.WriteAllTextAsync(path, JsonSerializer.Serialize(value, Options));
    }
}
