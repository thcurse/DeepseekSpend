using System.ComponentModel;
using System.Globalization;
using DeepSeekSpendWidget.Models;
using DeepSeekSpendWidget.ViewModels;

namespace DeepSeekSpendWidget.Tests;

public sealed class WidgetViewModelTests
{
    [Fact]
    public void Defaults_show_placeholders_and_initial_status()
    {
        var viewModel = new WidgetViewModel(CultureInfo.InvariantCulture);

        Assert.Equal("--", viewModel.BalanceText);
        Assert.Equal("--", viewModel.TodayCostText);
        Assert.Equal("--", viewModel.MonthCostText);
        Assert.Equal("--", viewModel.TodayTotalTokensText);
        Assert.Equal("--", viewModel.TodayInputTokensText);
        Assert.Equal("--", viewModel.TodayOutputTokensText);
        Assert.Null(viewModel.CurrentSnapshot);
        Assert.Equal(RefreshState.Initial, viewModel.State);
        Assert.Equal("等待首次刷新", viewModel.StatusText);
        Assert.Equal("尚未更新", viewModel.LastUpdatedText);
        Assert.False(viewModel.IsRefreshing);
    }

    [Fact]
    public void ApplySnapshot_sets_snapshot_first_and_formats_money_and_tokens()
    {
        var viewModel = new WidgetViewModel(CultureInfo.InvariantCulture);
        var changes = new List<string?>();
        viewModel.PropertyChanged += (_, args) => changes.Add(args.PropertyName);
        var snapshot = Snapshot();

        viewModel.ApplySnapshot(snapshot);

        Assert.Equal(nameof(WidgetViewModel.CurrentSnapshot), changes[0]);
        Assert.Same(snapshot, viewModel.CurrentSnapshot);
        Assert.Equal("¥1,234.50", viewModel.BalanceText);
        Assert.Equal("¥2.30", viewModel.TodayCostText);
        Assert.Equal("¥45.67", viewModel.MonthCostText);
        Assert.Equal("3,000", viewModel.TodayTotalTokensText);
        Assert.Equal("1,000", viewModel.TodayInputTokensText);
        Assert.Equal("2,000", viewModel.TodayOutputTokensText);
    }

    [Theory]
    [InlineData("Refreshing", "刷新中", true)]
    [InlineData("Fresh", "已更新", false)]
    [InlineData("Stale", "数据可能过期", false)]
    [InlineData("LoginRequired", "需要登录DeepSeek", false)]
    [InlineData("AdapterIncompatible", "接口数据格式已变化", false)]
    [InlineData("Initial", "等待首次刷新", false)]
    public void ApplyState_maps_status_and_last_updated(
        string stateName,
        string status,
        bool isRefreshing)
    {
        var viewModel = new WidgetViewModel(CultureInfo.InvariantCulture);
        var lastUpdated = new DateTimeOffset(2026, 7, 17, 12, 34, 56, TimeSpan.FromHours(8));

        viewModel.ApplyState(Enum.Parse<RefreshState>(stateName), lastUpdated);

        Assert.Equal(status, viewModel.StatusText);
        Assert.Equal(isRefreshing, viewModel.IsRefreshing);
        Assert.Equal("最后更新 12:34:56", viewModel.LastUpdatedText);
    }

    [Fact]
    public void Refreshing_and_stale_states_preserve_existing_snapshot_values()
    {
        var viewModel = new WidgetViewModel(CultureInfo.InvariantCulture);
        var snapshot = Snapshot();
        viewModel.ApplySnapshot(snapshot);

        viewModel.ApplyState(RefreshState.Refreshing, snapshot.ObservedAt);
        viewModel.ApplyState(RefreshState.Stale, snapshot.ObservedAt);

        Assert.Same(snapshot, viewModel.CurrentSnapshot);
        Assert.Equal("¥1,234.50", viewModel.BalanceText);
        Assert.Equal("3,000", viewModel.TodayTotalTokensText);
    }

    [Fact]
    public void ApplySnapshot_rejects_null()
    {
        var viewModel = new WidgetViewModel(CultureInfo.InvariantCulture);

        Assert.Throws<ArgumentNullException>(() => viewModel.ApplySnapshot(null!));
    }

    private static WidgetSnapshot Snapshot() => WidgetSnapshot.Create(
        "CNY",
        1234.50m,
        2.30m,
        45.67m,
        1000m,
        2000m,
        3000m,
        new DateTimeOffset(2026, 7, 17, 12, 34, 56, TimeSpan.FromHours(8)),
        "Asia/Shanghai");
}
