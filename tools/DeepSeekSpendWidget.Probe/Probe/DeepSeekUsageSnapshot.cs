namespace DeepSeekSpendWidget.Probe.Probe;

internal sealed record DeepSeekUsageSnapshot(
    decimal? CurrentBalance,
    decimal? TodayCost,
    decimal? MonthCost,
    decimal? TodayInputTokens,
    decimal? TodayOutputTokens,
    decimal? TodayTotalTokens,
    IReadOnlyList<string> MissingSources)
{
    internal bool IsComplete => MissingSources.Count == 0;
}
