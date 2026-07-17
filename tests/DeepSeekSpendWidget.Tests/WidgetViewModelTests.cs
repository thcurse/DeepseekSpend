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
    public void ApplySnapshot_notifies_only_after_all_snapshot_values_are_current()
    {
        var viewModel = new WidgetViewModel(CultureInfo.InvariantCulture);
        var snapshot = Snapshot();
        var notifications = 0;
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is not (
                nameof(WidgetViewModel.CurrentSnapshot)
                or nameof(WidgetViewModel.BalanceText)
                or nameof(WidgetViewModel.TodayCostText)
                or nameof(WidgetViewModel.MonthCostText)
                or nameof(WidgetViewModel.TodayTotalTokensText)
                or nameof(WidgetViewModel.TodayInputTokensText)
                or nameof(WidgetViewModel.TodayOutputTokensText)))
                return;
            notifications++;
            Assert.Same(snapshot, viewModel.CurrentSnapshot);
            Assert.Equal("¥1,234.50", viewModel.BalanceText);
            Assert.Equal("¥2.30", viewModel.TodayCostText);
            Assert.Equal("¥45.67", viewModel.MonthCostText);
            Assert.Equal("3,000", viewModel.TodayTotalTokensText);
            Assert.Equal("1,000", viewModel.TodayInputTokensText);
            Assert.Equal("2,000", viewModel.TodayOutputTokensText);
        };

        viewModel.ApplySnapshot(snapshot);

        Assert.Equal(7, notifications);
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
        var expectedState = Enum.Parse<RefreshState>(stateName);
        var notifications = 0;
        viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is not (
                nameof(WidgetViewModel.State)
                or nameof(WidgetViewModel.StatusText)
                or nameof(WidgetViewModel.IsRefreshing)
                or nameof(WidgetViewModel.LastUpdatedText)))
                return;
            notifications++;
            Assert.Equal(expectedState, viewModel.State);
            Assert.Equal(status, viewModel.StatusText);
            Assert.Equal(isRefreshing, viewModel.IsRefreshing);
            Assert.Equal("最后更新 12:34:56", viewModel.LastUpdatedText);
        };

        viewModel.ApplyState(expectedState, lastUpdated);

        Assert.Equal(4, notifications);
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
