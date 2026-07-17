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

    public string BalanceText => _balanceText;

    public string TodayCostText => _todayCostText;

    public string MonthCostText => _monthCostText;

    public string TodayTotalTokensText => _todayTotalTokensText;

    public string TodayInputTokensText => _todayInputTokensText;

    public string TodayOutputTokensText => _todayOutputTokensText;

    public RefreshState State => _state;

    public string StatusText => _statusText;

    public string LastUpdatedText => _lastUpdatedText;

    public bool IsRefreshing => _isRefreshing;

    public WidgetSnapshot? CurrentSnapshot => _currentSnapshot;

    public bool IsTokenPopupOpen
    {
        get => _isTokenPopupOpen;
        set => SetProperty(ref _isTokenPopupOpen, value);
    }

    internal void ApplySnapshot(WidgetSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var balanceText = FormatMoney(snapshot.Currency, snapshot.CurrentBalance);
        var todayCostText = FormatMoney(snapshot.Currency, snapshot.TodayCost);
        var monthCostText = FormatMoney(snapshot.Currency, snapshot.MonthCost);
        var todayTotalTokensText = snapshot.TodayTotalTokens.ToString("N0", _formatProvider);
        var todayInputTokensText = snapshot.TodayInputTokens.ToString("N0", _formatProvider);
        var todayOutputTokensText = snapshot.TodayOutputTokens.ToString("N0", _formatProvider);

        _currentSnapshot = snapshot;
        _balanceText = balanceText;
        _todayCostText = todayCostText;
        _monthCostText = monthCostText;
        _todayTotalTokensText = todayTotalTokensText;
        _todayInputTokensText = todayInputTokensText;
        _todayOutputTokensText = todayOutputTokensText;

        OnPropertyChanged(nameof(CurrentSnapshot));
        OnPropertyChanged(nameof(BalanceText));
        OnPropertyChanged(nameof(TodayCostText));
        OnPropertyChanged(nameof(MonthCostText));
        OnPropertyChanged(nameof(TodayTotalTokensText));
        OnPropertyChanged(nameof(TodayInputTokensText));
        OnPropertyChanged(nameof(TodayOutputTokensText));
    }

    internal void ApplyState(RefreshState state, DateTimeOffset? lastSuccessfulAt)
    {
        var statusText = state switch
        {
            RefreshState.Refreshing => "刷新中",
            RefreshState.Fresh => "已更新",
            RefreshState.Stale => "数据可能过期",
            RefreshState.LoginRequired => "需要登录DeepSeek",
            RefreshState.AdapterIncompatible => "接口数据格式已变化",
            _ => "等待首次刷新",
        };
        var isRefreshing = state == RefreshState.Refreshing;
        var lastUpdatedText = lastSuccessfulAt is null
            ? "尚未更新"
            : $"最后更新 {lastSuccessfulAt.Value:HH:mm:ss}";

        _state = state;
        _statusText = statusText;
        _isRefreshing = isRefreshing;
        _lastUpdatedText = lastUpdatedText;

        OnPropertyChanged(nameof(State));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(IsRefreshing));
        OnPropertyChanged(nameof(LastUpdatedText));
    }

    private string FormatMoney(string currency, decimal value)
    {
        var symbol = string.Equals(currency, "CNY", StringComparison.OrdinalIgnoreCase)
            ? "¥"
            : currency + " ";
        return symbol + value.ToString("N2", _formatProvider);
    }
}
