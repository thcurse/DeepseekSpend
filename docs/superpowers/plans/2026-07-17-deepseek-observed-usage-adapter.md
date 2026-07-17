# DeepSeek Observed Usage Adapter Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Convert the observed DeepSeek wallet, cost, and Token responses into an automatic CNY usage snapshot and show it in the running WPF probe.

**Architecture:** Extend the existing value-free JSON projector so decimal strings become in-memory numeric leaves while remaining redacted on disk. A pure `DeepSeekUsageSnapshotAdapter` selects the newest candidate for each known endpoint and aggregates wallet, daily cost, monthly cost, and daily Token buckets in `Asia/Shanghai`; the WPF window only formats and displays the resulting immutable snapshot.

**Tech Stack:** C# 14, .NET 10, WPF, WebView2, System.Text.Json, xUnit

---

## File map

- Modify `tools/DeepSeekSpendWidget.Probe/Probe/JsonShapeProjector.cs`: collect exact decimal strings in memory without changing sanitized JSON.
- Modify `tests/DeepSeekSpendWidget.Probe.Tests/JsonShapeProjectorTests.cs`: prove numeric-string values remain memory-only.
- Create `tools/DeepSeekSpendWidget.Probe/Probe/DeepSeekUsageSnapshot.cs`: immutable preview result.
- Create `tools/DeepSeekSpendWidget.Probe/Probe/DeepSeekUsageSnapshotAdapter.cs`: latest-candidate selection, Shanghai date handling, and aggregation.
- Create `tests/DeepSeekSpendWidget.Probe.Tests/DeepSeekUsageSnapshotAdapterTests.cs`: wallet, cost, Token, fallback, latest-candidate, and incomplete-data tests.
- Modify `tools/DeepSeekSpendWidget.Probe/MainWindow.xaml`: horizontal four-value preview and horizontal Token detail bubble.
- Modify `tools/DeepSeekSpendWidget.Probe/MainWindow.xaml.cs`: recompute and format the preview.

## Task 1: Collect decimal strings as memory-only numeric leaves

**Files:**
- Modify: `tests/DeepSeekSpendWidget.Probe.Tests/JsonShapeProjectorTests.cs`
- Modify: `tools/DeepSeekSpendWidget.Probe/Probe/JsonShapeProjector.cs`

- [ ] **Step 1: Write the failing numeric-string test**

Append this test to `JsonShapeProjectorTests`:

```csharp
[Fact]
public void Project_keeps_exact_decimal_strings_in_memory_but_redacts_them_on_disk()
{
    using var document = JsonDocument.Parse("""
    {
      "balance": "12.83",
      "cost": "0.0105",
      "label": "CNY"
    }
    """);

    var projection = JsonShapeProjector.Project(document.RootElement);

    Assert.Contains(
        projection.NumericLeaves,
        leaf => leaf.JsonPath == "$.balance" && leaf.Value == 12.83m);
    Assert.Contains(
        projection.NumericLeaves,
        leaf => leaf.JsonPath == "$.cost" && leaf.Value == 0.0105m);
    Assert.DoesNotContain("12.83", projection.SanitizedJson, StringComparison.Ordinal);
    Assert.DoesNotContain("0.0105", projection.SanitizedJson, StringComparison.Ordinal);
    Assert.Contains("\"balance\": \"<redacted>\"", projection.SanitizedJson);
    Assert.DoesNotContain(
        projection.NumericLeaves,
        leaf => leaf.JsonPath == "$.label");
}
```

- [ ] **Step 2: Run the test and verify RED**

Run:

```powershell
dotnet test tests/DeepSeekSpendWidget.Probe.Tests/DeepSeekSpendWidget.Probe.Tests.csproj --no-restore --filter "Project_keeps_exact_decimal_strings_in_memory"
```

Expected: FAIL because string values are not added to `NumericLeaves`.

- [ ] **Step 3: Add exact decimal-string collection**

Change both `JsonValueKind.String` branches in `WriteSanitized` and `CollectNumericLeaves` to call a new context method:

```csharp
case JsonValueKind.String:
    context.TryAddNumericString(element.GetString(), jsonPath);
    writer.WriteStringValue("<redacted>");
    break;
```

```csharp
case JsonValueKind.String:
    context.TryAddNumericString(element.GetString(), jsonPath);
    break;
```

Add this helper beside `TryGetExactDecimal`:

```csharp
private static bool TryGetExactDecimalString(string? rawValue, out decimal value)
{
    value = default;
    if (string.IsNullOrWhiteSpace(rawValue) || rawValue.Length > 128)
        return false;

    try
    {
        using var document = JsonDocument.Parse(rawValue);
        return document.RootElement.ValueKind == JsonValueKind.Number
            && TryGetExactDecimal(document.RootElement, out value);
    }
    catch (JsonException)
    {
        return false;
    }
}
```

Add this method to `ProjectionContext`:

```csharp
internal void TryAddNumericString(string? rawValue, string jsonPath)
{
    if (NumericCandidateCount >= MaxNumericLeaves
        || !TryGetExactDecimalString(rawValue, out var value))
        return;

    NumericLeaves.Add(new NumericLeaf(jsonPath, value));
}
```

Do not write the parsed value into `SanitizedJson`. Sensitive properties still bypass recursion before this method can run.

- [ ] **Step 4: Run projector and full tests**

Run:

```powershell
dotnet test tests/DeepSeekSpendWidget.Probe.Tests/DeepSeekSpendWidget.Probe.Tests.csproj --no-restore --filter JsonShapeProjectorTests
dotnet test DeepSeekSpendWidget.sln --no-restore
```

Expected: all projector tests and the full suite PASS.

- [ ] **Step 5: Commit**

```powershell
git add tools/DeepSeekSpendWidget.Probe/Probe/JsonShapeProjector.cs tests/DeepSeekSpendWidget.Probe.Tests/JsonShapeProjectorTests.cs
git commit -m "feat: retain numeric response strings in memory"
```

## Task 2: Aggregate the observed DeepSeek responses

**Files:**
- Create: `tools/DeepSeekSpendWidget.Probe/Probe/DeepSeekUsageSnapshot.cs`
- Create: `tools/DeepSeekSpendWidget.Probe/Probe/DeepSeekUsageSnapshotAdapter.cs`
- Create: `tests/DeepSeekSpendWidget.Probe.Tests/DeepSeekUsageSnapshotAdapterTests.cs`

- [ ] **Step 1: Write failing aggregation tests**

Create `DeepSeekUsageSnapshotAdapterTests.cs` with this fixture builder and four tests:

```csharp
using DeepSeekSpendWidget.Probe.Probe;

namespace DeepSeekSpendWidget.Probe.Tests;

public sealed class DeepSeekUsageSnapshotAdapterTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 7, 17, 12, 0, 0, TimeSpan.FromHours(8));

    [Fact]
    public void Build_aggregates_wallet_cost_and_today_token_buckets()
    {
        var today = Now.ToUnixTimeSeconds();
        var yesterday = Now.AddDays(-1).ToUnixTimeSeconds();
        ResponseCandidate[] candidates =
        [
            Candidate(
                "https://platform.deepseek.com/api/v0/users/{id}",
                new("$.data.biz_data.normal_wallets[0].balance", 12.83m),
                new("$.data.biz_data.bonus_wallets[0].balance", 0m),
                new("$.data.biz_data.monthly_costs[0].amount", 28.05m)),
            Candidate(
                "https://platform.deepseek.com/api/v0/usage/by_api_key/amount",
                TokenBucket(0, 0, today, hit: 100, miss: 20, output: 30)
                    .Concat(TokenBucket(1, 0, today, hit: 40, miss: 10, output: 5))
                    .Concat(TokenBucket(0, 1, yesterday, hit: 999, miss: 999, output: 999))
                    .ToArray()),
            Candidate(
                "https://platform.deepseek.com/api/v0/usage/by_api_key/cost",
                CostBucket(0, 0, today, 1.20m)
                    .Concat(CostBucket(1, 0, today, 0.30m))
                    .Concat(CostBucket(0, 1, yesterday, 9.99m))
                    .ToArray())
        ];

        var snapshot = DeepSeekUsageSnapshotAdapter.Build(candidates, Now);

        Assert.Equal(12.83m, snapshot.CurrentBalance);
        Assert.Equal(1.50m, snapshot.TodayCost);
        Assert.Equal(28.05m, snapshot.MonthCost);
        Assert.Equal(170m, snapshot.TodayInputTokens);
        Assert.Equal(35m, snapshot.TodayOutputTokens);
        Assert.Equal(205m, snapshot.TodayTotalTokens);
        Assert.True(snapshot.IsComplete);
    }

    [Fact]
    public void Build_uses_latest_candidate_and_falls_back_to_month_cost_buckets()
    {
        var monthStart = new DateTimeOffset(2026, 7, 1, 8, 0, 0, TimeSpan.FromHours(8));
        var old = Candidate(
            "https://platform.deepseek.com/api/v0/usage/by_api_key/cost",
            Now.AddMinutes(-5),
            CostBucket(0, 0, monthStart.ToUnixTimeSeconds(), 99m));
        var latest = Candidate(
            "https://platform.deepseek.com/api/v0/usage/by_api_key/cost",
            Now,
            CostBucket(0, 0, monthStart.ToUnixTimeSeconds(), 2m)
                .Concat(CostBucket(0, 1, Now.ToUnixTimeSeconds(), 3m))
                .ToArray());

        var snapshot = DeepSeekUsageSnapshotAdapter.Build([old, latest], Now);

        Assert.Equal(3m, snapshot.TodayCost);
        Assert.Equal(5m, snapshot.MonthCost);
    }

    [Fact]
    public void Build_returns_incomplete_snapshot_when_sources_are_missing()
    {
        var snapshot = DeepSeekUsageSnapshotAdapter.Build([], Now);

        Assert.False(snapshot.IsComplete);
        Assert.Null(snapshot.CurrentBalance);
        Assert.Null(snapshot.TodayTotalTokens);
        Assert.Contains("钱包", snapshot.MissingSources);
        Assert.Contains("费用", snapshot.MissingSources);
        Assert.Contains("Token", snapshot.MissingSources);
    }

    [Fact]
    public void Build_uses_AsiaShanghai_when_selecting_today_buckets()
    {
        var utcTimeThatIsTodayInShanghai =
            new DateTimeOffset(2026, 7, 16, 16, 30, 0, TimeSpan.Zero)
                .ToUnixTimeSeconds();
        var candidate = Candidate(
            "https://platform.deepseek.com/api/v0/usage/by_api_key/amount",
            TokenBucket(
                0, 0, utcTimeThatIsTodayInShanghai,
                hit: 10, miss: 20, output: 5).ToArray());

        var snapshot = DeepSeekUsageSnapshotAdapter.Build([candidate], Now);

        Assert.Equal(30m, snapshot.TodayInputTokens);
        Assert.Equal(5m, snapshot.TodayOutputTokens);
        Assert.Equal(35m, snapshot.TodayTotalTokens);
    }

    private static ResponseCandidate Candidate(
        string endpoint,
        params NumericLeaf[] leaves) => Candidate(endpoint, Now, leaves);

    private static ResponseCandidate Candidate(
        string endpoint,
        DateTimeOffset observedAt,
        params NumericLeaf[] leaves) => new(
            Guid.NewGuid(), "GET", endpoint, 200, "application/json", observedAt,
            new JsonShapeProjection("{}", leaves));

    private static IEnumerable<NumericLeaf> TokenBucket(
        int series, int bucket, long time, decimal hit, decimal miss, decimal output)
    {
        var root = $"$.data.biz_data.series[{series}].buckets[{bucket}]";
        yield return new NumericLeaf(root + ".time", time);
        yield return new NumericLeaf(root + ".usage.PROMPT_CACHE_HIT_TOKEN", hit);
        yield return new NumericLeaf(root + ".usage.PROMPT_CACHE_MISS_TOKEN", miss);
        yield return new NumericLeaf(root + ".usage.RESPONSE_TOKEN", output);
    }

    private static IEnumerable<NumericLeaf> CostBucket(
        int series, int bucket, long time, decimal cost)
    {
        var root = $"$.data.biz_data.data[0].series[{series}].buckets[{bucket}]";
        yield return new NumericLeaf(root + ".time", time);
        yield return new NumericLeaf(root + ".cost", cost);
    }
}
```

- [ ] **Step 2: Run and verify RED**

```powershell
dotnet test tests/DeepSeekSpendWidget.Probe.Tests/DeepSeekSpendWidget.Probe.Tests.csproj --no-restore --filter DeepSeekUsageSnapshotAdapterTests
```

Expected: FAIL because `DeepSeekUsageSnapshot` and `DeepSeekUsageSnapshotAdapter` do not exist.

- [ ] **Step 3: Add the snapshot model**

Create `DeepSeekUsageSnapshot.cs`:

```csharp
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
```

- [ ] **Step 4: Implement latest-candidate selection and aggregation**

Create `DeepSeekUsageSnapshotAdapter.cs` with this implementation:

```csharp
using System.Text.RegularExpressions;

namespace DeepSeekSpendWidget.Probe.Probe;

internal static class DeepSeekUsageSnapshotAdapter
{
    private const string WalletEndpointSuffix = "/api/v0/users/{id}";
    private const string AmountEndpointSuffix = "/api/v0/usage/by_api_key/amount";
    private const string CostEndpointSuffix = "/api/v0/usage/by_api_key/cost";
    private const string NormalBalancePath =
        "$.data.biz_data.normal_wallets[0].balance";
    private const string BonusBalancePath =
        "$.data.biz_data.bonus_wallets[0].balance";
    private const string MonthCostPath =
        "$.data.biz_data.monthly_costs[0].amount";

    private static readonly TimeZoneInfo Shanghai =
        TimeZoneInfo.FindSystemTimeZoneById("China Standard Time");
    private static readonly Regex TokenTimePath = new(
        @"^(?<root>\$\.data\.biz_data\.series\[\d+\]\.buckets\[\d+\])\.time$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex CostTimePath = new(
        @"^(?<root>\$\.data\.biz_data\.data\[0\]\.series\[\d+\]\.buckets\[\d+\])\.time$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    internal static DeepSeekUsageSnapshot Build(
        IReadOnlyList<ResponseCandidate> candidates,
        DateTimeOffset now)
    {
        var shanghaiNow = TimeZoneInfo.ConvertTime(now, Shanghai);
        var wallet = LatestWallet(candidates);
        var amount = Latest(candidates, AmountEndpointSuffix);
        var cost = Latest(candidates, CostEndpointSuffix);

        var balance = SumWalletBalance(wallet);
        var walletMonthCost = First(wallet, MonthCostPath);
        var tokenTotals = AggregateTokens(amount, shanghaiNow.Date);
        var costTotals = AggregateCosts(
            cost,
            shanghaiNow.Date,
            shanghaiNow.Year,
            shanghaiNow.Month);
        var monthCost = walletMonthCost ?? costTotals.Month;

        var missing = new List<string>();
        if (balance is null)
            missing.Add("钱包");
        if (costTotals.Today is null || monthCost is null)
            missing.Add("费用");
        if (tokenTotals is null)
            missing.Add("Token");

        return new DeepSeekUsageSnapshot(
            balance,
            costTotals.Today,
            monthCost,
            tokenTotals?.Input,
            tokenTotals?.Output,
            tokenTotals is null ? null : tokenTotals.Input + tokenTotals.Output,
            missing);
    }

    private static ResponseCandidate? Latest(
        IReadOnlyList<ResponseCandidate> candidates,
        string endpointSuffix) => candidates
        .Where(candidate => candidate.EndpointPath.EndsWith(
            endpointSuffix,
            StringComparison.Ordinal))
        .OrderByDescending(candidate => candidate.ObservedAt)
        .FirstOrDefault();

    private static ResponseCandidate? LatestWallet(
        IReadOnlyList<ResponseCandidate> candidates) => candidates
        .Where(candidate => candidate.EndpointPath.EndsWith(
            WalletEndpointSuffix,
            StringComparison.Ordinal))
        .Where(candidate => candidate.Projection.NumericLeaves.Any(leaf =>
            leaf.JsonPath.Contains(".normal_wallets[", StringComparison.Ordinal)
            || leaf.JsonPath.Contains(".bonus_wallets[", StringComparison.Ordinal)
            || leaf.JsonPath.Contains(".monthly_costs[", StringComparison.Ordinal)))
        .OrderByDescending(candidate => candidate.ObservedAt)
        .FirstOrDefault();

    private static decimal? SumWalletBalance(ResponseCandidate? candidate)
    {
        var normal = First(candidate, NormalBalancePath);
        var bonus = First(candidate, BonusBalancePath);
        return normal is null && bonus is null
            ? null
            : normal.GetValueOrDefault() + bonus.GetValueOrDefault();
    }

    private static decimal? First(ResponseCandidate? candidate, string path) =>
        candidate?.Projection.NumericLeaves
            .FirstOrDefault(leaf => string.Equals(
                leaf.JsonPath,
                path,
                StringComparison.Ordinal))
            ?.Value;

    private static TokenTotals? AggregateTokens(
        ResponseCandidate? candidate,
        DateTime targetDate)
    {
        if (candidate is null)
            return null;

        var values = ToPathValues(candidate);
        decimal input = 0;
        decimal output = 0;
        var found = false;
        foreach (var leaf in candidate.Projection.NumericLeaves)
        {
            var match = TokenTimePath.Match(leaf.JsonPath);
            if (!match.Success || ShanghaiDate(leaf.Value) != targetDate)
                continue;

            var root = match.Groups["root"].Value + ".usage.";
            var hitPath = root + "PROMPT_CACHE_HIT_TOKEN";
            var missPath = root + "PROMPT_CACHE_MISS_TOKEN";
            var outputPath = root + "RESPONSE_TOKEN";
            if (!values.ContainsKey(hitPath)
                && !values.ContainsKey(missPath)
                && !values.ContainsKey(outputPath))
                continue;

            found = true;
            input += Value(values, hitPath) + Value(values, missPath);
            output += Value(values, outputPath);
        }

        return found ? new TokenTotals(input, output) : null;
    }

    private static CostTotals AggregateCosts(
        ResponseCandidate? candidate,
        DateTime targetDate,
        int targetYear,
        int targetMonth)
    {
        if (candidate is null)
            return new CostTotals(null, null);

        var values = ToPathValues(candidate);
        decimal today = 0;
        decimal month = 0;
        var foundToday = false;
        var foundMonth = false;
        foreach (var leaf in candidate.Projection.NumericLeaves)
        {
            var match = CostTimePath.Match(leaf.JsonPath);
            var date = match.Success ? ShanghaiDate(leaf.Value) : null;
            if (date is null)
                continue;

            var costPath = match.Groups["root"].Value + ".cost";
            if (!values.TryGetValue(costPath, out var cost))
                continue;
            if (date.Value.Year == targetYear && date.Value.Month == targetMonth)
            {
                foundMonth = true;
                month += cost;
            }
            if (date.Value == targetDate)
            {
                foundToday = true;
                today += cost;
            }
        }

        return new CostTotals(
            foundToday ? today : null,
            foundMonth ? month : null);
    }

    private static Dictionary<string, decimal> ToPathValues(
        ResponseCandidate candidate) => candidate.Projection.NumericLeaves
        .GroupBy(leaf => leaf.JsonPath, StringComparer.Ordinal)
        .ToDictionary(
            group => group.Key,
            group => group.Last().Value,
            StringComparer.Ordinal);

    private static decimal Value(
        IReadOnlyDictionary<string, decimal> values,
        string path) => values.TryGetValue(path, out var value) ? value : 0;

    private static DateTime? ShanghaiDate(decimal unixSeconds)
    {
        if (unixSeconds != decimal.Truncate(unixSeconds)
            || unixSeconds < long.MinValue
            || unixSeconds > long.MaxValue)
            return null;

        try
        {
            return TimeZoneInfo.ConvertTime(
                DateTimeOffset.FromUnixTimeSeconds((long)unixSeconds),
                Shanghai).Date;
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private sealed record TokenTotals(decimal Input, decimal Output);
    private sealed record CostTotals(decimal? Today, decimal? Month);
}
```

- [ ] **Step 5: Run adapter and full tests**

```powershell
dotnet test tests/DeepSeekSpendWidget.Probe.Tests/DeepSeekSpendWidget.Probe.Tests.csproj --no-restore --filter DeepSeekUsageSnapshotAdapterTests
dotnet test DeepSeekSpendWidget.sln --no-restore
```

Expected: all adapter tests and the full suite PASS.

- [ ] **Step 6: Commit**

```powershell
git add tools/DeepSeekSpendWidget.Probe/Probe/DeepSeekUsageSnapshot.cs tools/DeepSeekSpendWidget.Probe/Probe/DeepSeekUsageSnapshotAdapter.cs tests/DeepSeekSpendWidget.Probe.Tests/DeepSeekUsageSnapshotAdapterTests.cs
git commit -m "feat: aggregate observed DeepSeek usage"
```

## Task 3: Show the automatic snapshot in the WPF probe

**Files:**
- Modify: `tools/DeepSeekSpendWidget.Probe/MainWindow.xaml`
- Modify: `tools/DeepSeekSpendWidget.Probe/MainWindow.xaml.cs`

- [ ] **Step 1: Add the horizontal preview layout**

Insert this block after the introductory text and before the capture buttons in `MainWindow.xaml`:

```xml
<Border Padding="10" Margin="0,0,0,10" CornerRadius="8" BorderBrush="#D8DEE9" BorderThickness="1" Background="#F8FAFC">
  <StackPanel>
    <Grid>
      <Grid.ColumnDefinitions>
        <ColumnDefinition Width="*" />
        <ColumnDefinition Width="*" />
        <ColumnDefinition Width="*" />
        <ColumnDefinition Width="*" />
      </Grid.ColumnDefinitions>
      <StackPanel Grid.Column="0">
        <TextBlock Text="总可用余额" Foreground="#64748B" />
        <TextBlock x:Name="BalanceValue" Margin="0,4,0,0" FontSize="17" FontWeight="SemiBold" Text="--" />
      </StackPanel>
      <StackPanel Grid.Column="1">
        <TextBlock Text="今日消费" Foreground="#64748B" />
        <TextBlock x:Name="TodayCostValue" Margin="0,4,0,0" FontSize="17" FontWeight="SemiBold" Text="--" />
      </StackPanel>
      <StackPanel Grid.Column="2">
        <TextBlock Text="本月消费" Foreground="#64748B" />
        <TextBlock x:Name="MonthCostValue" Margin="0,4,0,0" FontSize="17" FontWeight="SemiBold" Text="--" />
      </StackPanel>
      <ToggleButton x:Name="TokenPreviewButton" Grid.Column="3" Padding="6,2" HorizontalContentAlignment="Left"
                    Background="Transparent" BorderThickness="0" Click="TokenPreviewButton_Click">
        <StackPanel>
          <TextBlock Text="今日总 Token" Foreground="#64748B" />
          <TextBlock x:Name="TodayTotalTokensValue" Margin="0,4,0,0" FontSize="17" FontWeight="SemiBold" Text="--" />
        </StackPanel>
      </ToggleButton>
    </Grid>
    <Border x:Name="TokenDetailsBubble" Visibility="Collapsed" Margin="0,10,0,0" Padding="8"
            CornerRadius="6" Background="White" BorderBrush="#CBD5E1" BorderThickness="1">
      <UniformGrid Columns="3">
        <StackPanel><TextBlock Text="输入 Token" Foreground="#64748B"/><TextBlock x:Name="TodayInputTokensValue" FontWeight="SemiBold" Text="--"/></StackPanel>
        <StackPanel><TextBlock Text="输出 Token" Foreground="#64748B"/><TextBlock x:Name="TodayOutputTokensValue" FontWeight="SemiBold" Text="--"/></StackPanel>
        <StackPanel><TextBlock Text="总 Token" Foreground="#64748B"/><TextBlock x:Name="TokenBubbleTotalValue" FontWeight="SemiBold" Text="--"/></StackPanel>
      </UniformGrid>
    </Border>
    <TextBlock x:Name="SnapshotStatus" Margin="0,8,0,0" Foreground="#64748B" Text="等待捕获钱包、费用和 Token 响应。" TextWrapping="Wrap" />
  </StackPanel>
</Border>
```

- [ ] **Step 2: Wire snapshot refresh and formatting**

In `MainWindow.xaml.cs`, call `RefreshSnapshot()`:

- after adding a captured candidate;
- after clearing candidates in `StartButton_Click`;
- after stopping capture.

Add these methods:

```csharp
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
```

The candidate callback must remain on the Dispatcher before it mutates `_candidates` or UI controls:

```csharp
private void OnCandidateCaptured(object? sender, ResponseCandidate candidate)
{
    Dispatcher.Invoke(() =>
    {
        _candidates.Add(candidate);
        RefreshSnapshot();
    });
}
```

- [ ] **Step 3: Stop the running probe and build**

Close the currently running probe window, or run:

```powershell
Get-Process DeepSeekSpendWidget.Probe -ErrorAction SilentlyContinue | Stop-Process
dotnet build tools/DeepSeekSpendWidget.Probe/DeepSeekSpendWidget.Probe.csproj -c Debug --no-restore
```

Expected: build succeeds with zero warnings and zero errors.

- [ ] **Step 4: Run the full suite**

```powershell
dotnet test DeepSeekSpendWidget.sln -c Debug --no-build --no-restore
git diff --check
```

Expected: all tests PASS and `git diff --check` produces no output.

- [ ] **Step 5: Commit**

```powershell
git add tools/DeepSeekSpendWidget.Probe/MainWindow.xaml tools/DeepSeekSpendWidget.Probe/MainWindow.xaml.cs
git commit -m "feat: preview observed DeepSeek usage"
```

## Task 4: Run the observed-response acceptance check

**Files:**
- No source changes expected.

- [ ] **Step 1: Launch the probe visibly**

```powershell
Start-Process tools/DeepSeekSpendWidget.Probe/bin/Debug/net10.0-windows/DeepSeekSpendWidget.Probe.exe
```

Expected: the existing WebView2 profile restores the DeepSeek session.

- [ ] **Step 2: Capture a fresh usage-page refresh**

Click “开始捕获”, open or refresh “用量信息”, and click “停止捕获”.

Expected: the status reports at least the wallet, `/usage/by_api_key/amount`, and `/usage/by_api_key/cost` candidates.

- [ ] **Step 3: Compare the preview with the page**

Compare total available balance, today cost, month cost, and today Token for the same visible date window. Click the Token area and verify:

```text
输入 Token + 输出 Token = 总 Token
```

Expected: all four headline values match the page, and the horizontal bubble arithmetic is exact.

- [ ] **Step 4: Record only the result in the task handoff**

Do not add raw API responses or observed values to Git. Report which metrics matched and any field-path mismatch in the task response.
