using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using DeepSeekSpendWidget.Models;

namespace DeepSeekSpendWidget.ViewModels;

internal sealed class WidgetViewModel : ObservableObject
{
    private readonly IFormatProvider _formatProvider;
    private string _balanceText = "--";
    private string _todayCostText = "--";
    private string _monthCostText = "--";
    private string _todayTotalTokensText = "--";
    private string _todayInputTokensText = "--";
    private string _todayOutputTokensText = "--";
    private RefreshState _state = RefreshState.Initial;
    private string _statusText = "等待首次刷新";
    private string _lastUpdatedText = "尚未更新";
    private bool _isRefreshing;
    private WidgetSnapshot? _currentSnapshot;
    private bool _isTokenPopupOpen;

    internal WidgetViewModel(IFormatProvider? formatProvider = null)
    {
        _formatProvider = formatProvider ?? CultureInfo.CurrentCulture;
    }

    public string BalanceText
    {
        get => _balanceText;
        private set => SetProperty(ref _balanceText, value);
    }

    public string TodayCostText
    {
        get => _todayCostText;
        private set => SetProperty(ref _todayCostText, value);
    }

    public string MonthCostText
    {
        get => _monthCostText;
        private set => SetProperty(ref _monthCostText, value);
    }

    public string TodayTotalTokensText
    {
        get => _todayTotalTokensText;
        private set => SetProperty(ref _todayTotalTokensText, value);
    }

    public string TodayInputTokensText
    {
        get => _todayInputTokensText;
        private set => SetProperty(ref _todayInputTokensText, value);
    }

    public string TodayOutputTokensText
    {
        get => _todayOutputTokensText;
        private set => SetProperty(ref _todayOutputTokensText, value);
    }

    public RefreshState State
    {
        get => _state;
        private set => SetProperty(ref _state, value);
    }

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public string LastUpdatedText
    {
        get => _lastUpdatedText;
        private set => SetProperty(ref _lastUpdatedText, value);
    }

    public bool IsRefreshing
    {
        get => _isRefreshing;
        private set => SetProperty(ref _isRefreshing, value);
    }

    public WidgetSnapshot? CurrentSnapshot
    {
        get => _currentSnapshot;
        private set => SetProperty(ref _currentSnapshot, value);
    }

    public bool IsTokenPopupOpen
    {
        get => _isTokenPopupOpen;
        set => SetProperty(ref _isTokenPopupOpen, value);
    }

    internal void ApplySnapshot(WidgetSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        CurrentSnapshot = snapshot;
        BalanceText = FormatMoney(snapshot.Currency, snapshot.CurrentBalance);
        TodayCostText = FormatMoney(snapshot.Currency, snapshot.TodayCost);
        MonthCostText = FormatMoney(snapshot.Currency, snapshot.MonthCost);
        TodayTotalTokensText = snapshot.TodayTotalTokens.ToString("N0", _formatProvider);
        TodayInputTokensText = snapshot.TodayInputTokens.ToString("N0", _formatProvider);
        TodayOutputTokensText = snapshot.TodayOutputTokens.ToString("N0", _formatProvider);
    }

    internal void ApplyState(RefreshState state, DateTimeOffset? lastSuccessfulAt)
    {
        State = state;
        StatusText = state switch
        {
            RefreshState.Refreshing => "刷新中",
            RefreshState.Fresh => "已更新",
            RefreshState.Stale => "数据可能过期",
            RefreshState.LoginRequired => "需要登录DeepSeek",
            RefreshState.AdapterIncompatible => "接口数据格式已变化",
            _ => "等待首次刷新",
        };
        IsRefreshing = state == RefreshState.Refreshing;
        LastUpdatedText = lastSuccessfulAt is null
            ? "尚未更新"
            : $"最后更新 {lastSuccessfulAt.Value:HH:mm:ss}";
    }

    private string FormatMoney(string currency, decimal value)
    {
        var symbol = string.Equals(currency, "CNY", StringComparison.OrdinalIgnoreCase)
            ? "¥"
            : currency + " ";
        return symbol + value.ToString("N2", _formatProvider);
    }
}
