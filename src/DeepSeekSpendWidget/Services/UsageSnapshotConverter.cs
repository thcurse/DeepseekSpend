using DeepSeekSpendWidget.Models;
using DeepSeekSpendWidget.Probe.Probe;

namespace DeepSeekSpendWidget.Services;

internal static class UsageSnapshotConverter
{
    internal static UsageRefreshResult Convert(
        DeepSeekUsageSnapshot source,
        DateTimeOffset observedAt)
    {
        ArgumentNullException.ThrowIfNull(source);

        if (source.MissingSources is null
            || source.MissingSources.Count != 0
            || !source.CurrentBalance.HasValue
            || !source.TodayCost.HasValue
            || !source.MonthCost.HasValue
            || !source.TodayInputTokens.HasValue
            || !source.TodayOutputTokens.HasValue
            || !source.TodayTotalTokens.HasValue)
        {
            return UsageRefreshResult.Failed(UsageRefreshFailure.AdapterIncompatible);
        }

        try
        {
            return UsageRefreshResult.Success(WidgetSnapshot.Create(
                "CNY",
                source.CurrentBalance.Value,
                source.TodayCost.Value,
                source.MonthCost.Value,
                source.TodayInputTokens.Value,
                source.TodayOutputTokens.Value,
                source.TodayTotalTokens.Value,
                observedAt,
                "Asia/Shanghai"));
        }
        catch (ArgumentException)
        {
            return UsageRefreshResult.Failed(UsageRefreshFailure.AdapterIncompatible);
        }
        catch (OverflowException)
        {
            return UsageRefreshResult.Failed(UsageRefreshFailure.AdapterIncompatible);
        }
    }
}
