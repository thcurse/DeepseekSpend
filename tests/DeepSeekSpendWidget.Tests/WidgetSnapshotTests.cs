using DeepSeekSpendWidget.Models;

namespace DeepSeekSpendWidget.Tests;

public sealed class WidgetSnapshotTests
{
    private static readonly DateTimeOffset ObservedAt =
        new(2026, 7, 17, 12, 30, 0, TimeSpan.FromHours(8));

    [Fact]
    public void Create_preserves_all_values()
    {
        var snapshot = WidgetSnapshot.Create(
            "CNY",
            12.84m,
            0m,
            19.50m,
            100m,
            20m,
            120m,
            ObservedAt,
            "Asia/Shanghai");

        Assert.Equal("CNY", snapshot.Currency);
        Assert.Equal(12.84m, snapshot.CurrentBalance);
        Assert.Equal(0m, snapshot.TodayCost);
        Assert.Equal(19.50m, snapshot.MonthCost);
        Assert.Equal(100m, snapshot.TodayInputTokens);
        Assert.Equal(20m, snapshot.TodayOutputTokens);
        Assert.Equal(120m, snapshot.TodayTotalTokens);
        Assert.Equal(ObservedAt, snapshot.ObservedAt);
        Assert.Equal("Asia/Shanghai", snapshot.BillingTimeZone);
    }

    [Fact]
    public void Snapshot_values_are_exposed_as_public_read_only_properties()
    {
        var properties = typeof(WidgetSnapshot).GetProperties();

        Assert.Equal(9, properties.Length);
        Assert.All(properties, property =>
        {
            Assert.True(property.GetMethod?.IsPublic);
            Assert.Null(property.SetMethod);
        });
    }

    [Theory]
    [InlineData("Currency")]
    [InlineData("BillingTimeZone")]
    [InlineData("CurrentBalance")]
    [InlineData("TodayCost")]
    [InlineData("MonthCost")]
    [InlineData("TodayInputTokens")]
    [InlineData("TodayOutputTokens")]
    [InlineData("TodayTotalTokens")]
    public void Create_rejects_blank_required_strings_and_negative_numbers(string invalidField)
    {
        var currency = invalidField == "Currency" ? " " : "CNY";
        var billingTimeZone = invalidField == "BillingTimeZone" ? string.Empty : "Asia/Shanghai";
        var currentBalance = invalidField == "CurrentBalance" ? -1m : 12.84m;
        var todayCost = invalidField == "TodayCost" ? -1m : 0m;
        var monthCost = invalidField == "MonthCost" ? -1m : 19.50m;
        var inputTokens = invalidField == "TodayInputTokens" ? -1m : 100m;
        var outputTokens = invalidField == "TodayOutputTokens" ? -1m : 20m;
        var totalTokens = invalidField == "TodayTotalTokens" ? -1m : 120m;

        Assert.Throws<ArgumentException>(() => WidgetSnapshot.Create(
            currency,
            currentBalance,
            todayCost,
            monthCost,
            inputTokens,
            outputTokens,
            totalTokens,
            ObservedAt,
            billingTimeZone));
    }

    [Fact]
    public void Create_rejects_token_total_that_does_not_match_components()
    {
        Assert.Throws<ArgumentException>(() => WidgetSnapshot.Create(
            "CNY",
            12.84m,
            0m,
            19.50m,
            100m,
            20m,
            121m,
            ObservedAt,
            "Asia/Shanghai"));
    }

    [Fact]
    public void Create_accepts_zero_amounts_and_tokens()
    {
        var snapshot = WidgetSnapshot.Create(
            "CNY",
            0m,
            0m,
            0m,
            0m,
            0m,
            0m,
            ObservedAt,
            "Asia/Shanghai");

        Assert.Equal(0m, snapshot.CurrentBalance);
        Assert.Equal(0m, snapshot.TodayCost);
        Assert.Equal(0m, snapshot.MonthCost);
        Assert.Equal(0m, snapshot.TodayInputTokens);
        Assert.Equal(0m, snapshot.TodayOutputTokens);
        Assert.Equal(0m, snapshot.TodayTotalTokens);
    }

    [Fact]
    public void AppSettings_default_matches_first_run_behavior()
    {
        var settings = AppSettings.Default;

        Assert.True(settings.IsVisible);
        Assert.False(settings.IsTopmost);
        Assert.True(settings.IsAutostartEnabled);
        Assert.Null(settings.Left);
        Assert.Null(settings.Top);
    }

    [Fact]
    public void RefreshState_defines_all_widget_lifecycle_states()
    {
        Assert.Equal(
            [
                RefreshState.Initial,
                RefreshState.Refreshing,
                RefreshState.Fresh,
                RefreshState.Stale,
                RefreshState.LoginRequired,
                RefreshState.AdapterIncompatible,
            ],
            Enum.GetValues<RefreshState>());
    }
}
