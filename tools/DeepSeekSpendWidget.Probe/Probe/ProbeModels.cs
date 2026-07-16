namespace DeepSeekSpendWidget.Probe.Probe;

internal enum ProbeMetric
{
    CurrentBalance,
    TodayCost,
    MonthCost,
    TodayInputTokens,
    TodayOutputTokens,
    TodayTotalTokens
}

internal sealed record NumericLeaf(string JsonPath, decimal Value)
{
    public string Display => $"{JsonPath} = {Value}";
}

internal sealed record UnsupportedNumericLeaf(string JsonPath, string Reason);

internal sealed record JsonShapeProjection(string SanitizedJson, IReadOnlyList<NumericLeaf> NumericLeaves)
{
    public IReadOnlyList<UnsupportedNumericLeaf> UnsupportedNumericLeaves { get; init; } = [];
}

internal sealed record ResponseCandidate(Guid Id, string Method, string EndpointPath, int StatusCode, string ContentType, DateTimeOffset ObservedAt, JsonShapeProjection Projection);
internal sealed record MetricAssignment(ProbeMetric Metric, Guid CandidateId, string EndpointPath, string JsonPath);
internal sealed record ProbeVerdict(bool SessionRestored, bool PortalNumbersMatched, DateTimeOffset ConfirmedAt);
