using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using DeepSeekSpendWidget.Probe.Probe;
using Microsoft.Web.WebView2.Core;

namespace DeepSeekSpendWidget.Probe;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<ResponseCandidate> _candidates = [];
    private readonly Dictionary<ProbeMetric, MetricAssignment> _assignments = [];
    private WebView2NetworkObserver? _observer;

    public MainWindow()
    {
        InitializeComponent();
        CandidateList.ItemsSource = _candidates;
        MetricCombo.ItemsSource = Enum.GetValues<ProbeMetric>();
        MetricCombo.SelectedIndex = 0;
        Loaded += OnLoaded;
        Closed += OnClosed;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            var environment = await CoreWebView2Environment.CreateAsync(
                userDataFolder: WebViewProfilePaths.GetCurrentUserDataFolder());
            await Browser.EnsureCoreWebView2Async(environment);
            Browser.CoreWebView2.Settings.AreDevToolsEnabled = false;
            _observer = new WebView2NetworkObserver(Browser.CoreWebView2);
            _observer.CandidateCaptured += OnCandidateCaptured;
            BrowserStatus.Text = "WebView2 已就绪；请登录并打开用量信息页面。";
            StartButton.IsEnabled = true;
            Browser.Source = new Uri("https://platform.deepseek.com/");
        }
        catch (Exception exception)
        {
            BrowserStatus.Text = "WebView2 初始化失败：" + exception.Message;
        }
    }

    private void OnCandidateCaptured(object? sender, ResponseCandidate candidate)
    {
        Dispatcher.Invoke(() =>
        {
            _candidates.Add(candidate);
            RefreshSnapshot();
        });
    }

    private void HomeButton_Click(object sender, RoutedEventArgs e)
    {
        Browser.Source = new Uri("https://platform.deepseek.com/");
    }

    private void StartButton_Click(object sender, RoutedEventArgs e)
    {
        _candidates.Clear();
        RefreshSnapshot();
        _assignments.Clear();
        UpdateAssignmentSummary();
        _observer?.Start();
        StartButton.IsEnabled = false;
        StopButton.IsEnabled = true;
        BrowserStatus.Text = "正在捕获允许范围内的 JSON 响应。";
    }

    private void StopButton_Click(object sender, RoutedEventArgs e)
    {
        _observer?.Stop();
        RefreshSnapshot();
        StartButton.IsEnabled = true;
        StopButton.IsEnabled = false;
        BrowserStatus.Text = $"捕获已停止，共 {_candidates.Count} 个候选响应。";
    }

    private void CandidateList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        NumericLeafList.ItemsSource =
            (CandidateList.SelectedItem as ResponseCandidate)?.Projection.NumericLeaves;
    }

    private void AssignButton_Click(object sender, RoutedEventArgs e)
    {
        if (MetricCombo.SelectedItem is not ProbeMetric metric
            || CandidateList.SelectedItem is not ResponseCandidate candidate
            || NumericLeafList.SelectedItem is not NumericLeaf leaf)
        {
            MessageBox.Show("请依次选择指标、候选响应和数值路径。", "无法分配");
            return;
        }

        _assignments[metric] = new MetricAssignment(
            metric, candidate.Id, candidate.EndpointPath, leaf.JsonPath);
        UpdateAssignmentSummary();
    }

    private async void ExportButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var output = Path.GetFullPath(Path.Combine(
                AppContext.BaseDirectory,
                "..", "..", "..", "..", "..",
                "docs", "superpowers", "contracts", "deepseek-web-usage-v1"));
            var verdict = new ProbeVerdict(
                SessionRestoredCheck.IsChecked == true,
                PortalMatchedCheck.IsChecked == true,
                DateTimeOffset.UtcNow);
            await ProbeContractExporter.ExportAsync(
                output, _candidates, _assignments.Values.ToArray(), verdict);
            ExportStatus.Text = "通过。脱敏契约已写入：" + output;
        }
        catch (Exception exception)
        {
            ExportStatus.Text = "未通过：" + exception.Message;
        }
    }

    private void RefreshSnapshot()
    {
        var snapshot = DeepSeekUsageSnapshotAdapter.Build(_candidates, DateTimeOffset.UtcNow);
        BalanceValue.Text = FormatMoney(snapshot.CurrentBalance);
        TodayCostValue.Text = FormatMoney(snapshot.TodayCost);
        MonthCostValue.Text = FormatMoney(snapshot.MonthCost);
        TodayInputTokensValue.Text = FormatTokens(snapshot.TodayInputTokens);
        TodayOutputTokensValue.Text = FormatTokens(snapshot.TodayOutputTokens);
        TodayTotalTokensValue.Text = FormatTokens(snapshot.TodayTotalTokens);
        TokenBubbleTotalValue.Text = TodayTotalTokensValue.Text;
        SnapshotStatus.Text = snapshot.IsComplete
            ? "自动汇总完成（CNY，Asia/Shanghai）。"
            : "仍缺少：" + string.Join("、", snapshot.MissingSources);
    }

    private static string FormatMoney(decimal? value) =>
        value is decimal amount ? $"¥{amount:N2}" : "--";

    private static string FormatTokens(decimal? value) =>
        value is decimal tokens ? $"{tokens:N0}" : "--";

    private void TokenPreviewButton_Click(object sender, RoutedEventArgs e)
    {
        TokenDetailsBubble.Visibility = TokenPreviewButton.IsChecked == true
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void UpdateAssignmentSummary()
    {
        AssignmentSummary.Text = string.Join(
            Environment.NewLine,
            _assignments.OrderBy(x => x.Key)
                .Select(x => $"{x.Key}: {x.Value.EndpointPath} {x.Value.JsonPath}"));
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        if (_observer is not null)
        {
            _observer.CandidateCaptured -= OnCandidateCaptured;
            _observer.Dispose();
        }
    }
}
