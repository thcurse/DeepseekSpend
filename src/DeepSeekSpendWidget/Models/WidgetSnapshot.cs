namespace DeepSeekSpendWidget.Models;

internal sealed record WidgetSnapshot
{
    private WidgetSnapshot(
        string currency,
        decimal currentBalance,
        decimal todayCost,
        decimal monthCost,
        decimal todayInputTokens,
        decimal todayOutputTokens,
        decimal todayTotalTokens,
        DateTimeOffset observedAt,
        string billingTimeZone)
    {
        Currency = currency;
        CurrentBalance = currentBalance;
        TodayCost = todayCost;
        MonthCost = monthCost;
        TodayInputTokens = todayInputTokens;
        TodayOutputTokens = todayOutputTokens;
        TodayTotalTokens = todayTotalTokens;
        ObservedAt = observedAt;
        BillingTimeZone = billingTimeZone;
    }

    public string Currency { get; }

    public decimal CurrentBalance { get; }

    public decimal TodayCost { get; }

    public decimal MonthCost { get; }

    public decimal TodayInputTokens { get; }

    public decimal TodayOutputTokens { get; }

    public decimal TodayTotalTokens { get; }

    public DateTimeOffset ObservedAt { get; }

    public string BillingTimeZone { get; }

    internal static WidgetSnapshot Create(
        string currency,
        decimal currentBalance,
        decimal todayCost,
        decimal monthCost,
        decimal todayInputTokens,
        decimal todayOutputTokens,
        decimal todayTotalTokens,
        DateTimeOffset observedAt,
        string billingTimeZone)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(currency);
        ArgumentException.ThrowIfNullOrWhiteSpace(billingTimeZone);
        EnsureNonNegative(currentBalance, nameof(currentBalance));
        EnsureNonNegative(todayCost, nameof(todayCost));
        EnsureNonNegative(monthCost, nameof(monthCost));
        EnsureNonNegative(todayInputTokens, nameof(todayInputTokens));
        EnsureNonNegative(todayOutputTokens, nameof(todayOutputTokens));
        EnsureNonNegative(todayTotalTokens, nameof(todayTotalTokens));

        if (todayTotalTokens != todayInputTokens + todayOutputTokens)
            throw new ArgumentException("Total tokens must equal input tokens plus output tokens.", nameof(todayTotalTokens));

        return new WidgetSnapshot(
            currency,
            currentBalance,
            todayCost,
            monthCost,
            todayInputTokens,
            todayOutputTokens,
            todayTotalTokens,
            observedAt,
            billingTimeZone);
    }

    private static void EnsureNonNegative(decimal value, string paramName)
    {
        if (value < 0m)
            throw new ArgumentException("Value must be non-negative.", paramName);
    }
}

internal enum RefreshState
{
    Initial,
    Refreshing,
    Fresh,
    Stale,
    LoginRequired,
    AdapterIncompatible
}
