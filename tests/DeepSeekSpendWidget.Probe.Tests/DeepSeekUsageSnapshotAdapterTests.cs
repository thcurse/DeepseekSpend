using DeepSeekSpendWidget.Probe.Probe;

namespace DeepSeekSpendWidget.Probe.Tests;

public sealed class DeepSeekUsageSnapshotAdapterTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 7, 17, 12, 0, 0, TimeSpan.FromHours(8));

    [Fact]
    public void Build_aggregates_wallet_cost_and_today_token_buckets()
    {
        var candidates = new[]
        {
            Candidate(
                "/api/v0/users/42",
                Now.AddMinutes(-3),
                [
                    new NumericLeaf("$.data.biz_data.normal_wallets[0].balance", 12.83m),
                    new NumericLeaf("$.data.biz_data.bonus_wallets[0].balance", 0m),
                    new NumericLeaf("$.data.biz_data.monthly_costs[0].amount", 28.05m),
                ]),
            Candidate(
                "/api/v0/usage/by_api_key/amount",
                Now.AddMinutes(-2),
                TokenBucket(0, 0, new DateTimeOffset(2026, 7, 17, 8, 0, 0, TimeSpan.FromHours(8)), 100m, 20m, 30m),
                TokenBucket(1, 0, new DateTimeOffset(2026, 7, 17, 9, 0, 0, TimeSpan.FromHours(8)), 40m, 10m, 5m),
                TokenBucket(0, 1, new DateTimeOffset(2026, 7, 16, 23, 0, 0, TimeSpan.FromHours(8)), 999m, 999m, 999m)),
            Candidate(
                "/api/v0/usage/by_api_key/cost",
                Now.AddMinutes(-1),
                CostBucket(0, 0, new DateTimeOffset(2026, 7, 17, 8, 0, 0, TimeSpan.FromHours(8)), 1.20m),
                CostBucket(1, 0, new DateTimeOffset(2026, 7, 17, 9, 0, 0, TimeSpan.FromHours(8)), 0.30m),
                CostBucket(0, 1, new DateTimeOffset(2026, 7, 16, 23, 0, 0, TimeSpan.FromHours(8)), 9.99m)),
        };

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
        var candidates = new[]
        {
            Candidate(
                "/api/v0/users/42",
                Now.AddMinutes(-4),
                [new NumericLeaf("$.data.biz_data.normal_wallets[0].balance", 12m)]),
            Candidate(
                "/api/v0/usage/by_api_key/cost",
                Now.AddMinutes(-3),
                CostBucket(0, 0, new DateTimeOffset(2026, 7, 17, 8, 0, 0, TimeSpan.FromHours(8)), 99m)),
            Candidate(
                "/api/v0/usage/by_api_key/cost",
                Now.AddMinutes(-2),
                CostBucket(0, 0, new DateTimeOffset(2026, 7, 1, 8, 0, 0, TimeSpan.FromHours(8)), 2m),
                CostBucket(0, 1, new DateTimeOffset(2026, 7, 17, 8, 0, 0, TimeSpan.FromHours(8)), 3m)),
        };

        var snapshot = DeepSeekUsageSnapshotAdapter.Build(candidates, Now);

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
        Assert.Equal(new[] { "钱包", "费用", "Token" }, snapshot.MissingSources);
    }

    [Fact]
    public void Build_uses_AsiaShanghai_when_selecting_today_buckets()
    {
        var utcNow = new DateTimeOffset(2026, 7, 16, 16, 30, 0, TimeSpan.Zero);
        var candidates = new[]
        {
            Candidate(
                "/api/v0/usage/by_api_key/amount",
                utcNow,
                TokenBucket(0, 0, utcNow, 10m, 20m, 5m)),
        };

        var snapshot = DeepSeekUsageSnapshotAdapter.Build(candidates, utcNow);

        Assert.Equal(30m, snapshot.TodayInputTokens);
        Assert.Equal(5m, snapshot.TodayOutputTokens);
        Assert.Equal(35m, snapshot.TodayTotalTokens);
    }

    [Fact]
    public void Build_filters_wallet_shapes_and_uses_the_last_duplicate_value()
    {
        var candidates = new[]
        {
            Candidate(
                "/api/v0/users/42",
                Now.AddMinutes(-3),
                [new NumericLeaf("$.data.biz_data.normal_wallets[0].balance", 1m)]),
            Candidate(
                "/api/v0/users/42",
                Now.AddMinutes(-2),
                [
                    new NumericLeaf("$.data.biz_data.normal_wallets[0].balance", 2m),
                    new NumericLeaf("$.data.biz_data.normal_wallets[0].balance", 3m),
                ]),
            Candidate(
                "/api/v0/users/42",
                Now.AddMinutes(-1),
                [new NumericLeaf("$.data.biz_data.profile.balance", 99m)]),
        };

        var snapshot = DeepSeekUsageSnapshotAdapter.Build(candidates, Now);

        Assert.Equal(3m, snapshot.CurrentBalance);
    }

    [Fact]
    public void Build_ignores_fractional_overflowing_and_out_of_range_bucket_times()
    {
        const string tokenRoot = "$.data.biz_data.series[0].buckets[0]";
        const string secondTokenRoot = "$.data.biz_data.series[0].buckets[1]";
        const string costRoot = "$.data.biz_data.data[0].series[0].buckets[0]";
        var candidates = new[]
        {
            Candidate(
                "/api/v0/usage/by_api_key/amount",
                Now,
                [
                    new NumericLeaf($"{tokenRoot}.time", 1.5m),
                    new NumericLeaf($"{tokenRoot}.usage.RESPONSE_TOKEN", 100m),
                    new NumericLeaf($"{secondTokenRoot}.time", long.MaxValue),
                    new NumericLeaf($"{secondTokenRoot}.usage.RESPONSE_TOKEN", 200m),
                ]),
            Candidate(
                "/api/v0/usage/by_api_key/cost",
                Now,
                [
                    new NumericLeaf($"{costRoot}.time", decimal.MaxValue),
                    new NumericLeaf($"{costRoot}.cost", 300m),
                ]),
        };

        var snapshot = DeepSeekUsageSnapshotAdapter.Build(candidates, Now);

        Assert.Null(snapshot.TodayTotalTokens);
        Assert.Null(snapshot.TodayCost);
        Assert.Null(snapshot.MonthCost);
    }

    private static ResponseCandidate Candidate(
        string endpointPath,
        DateTimeOffset observedAt,
        params NumericLeaf[][] leafGroups)
    {
        return new ResponseCandidate(
            Guid.NewGuid(),
            "GET",
            endpointPath,
            200,
            "application/json",
            observedAt,
            new JsonShapeProjection(
                "{}",
                leafGroups.SelectMany(static group => group).ToArray()));
    }

    private static NumericLeaf[] TokenBucket(
        int series,
        int bucket,
        DateTimeOffset time,
        decimal hit,
        decimal miss,
        decimal response)
    {
        var root = $"$.data.biz_data.series[{series}].buckets[{bucket}]";
        return
        [
            new NumericLeaf($"{root}.time", time.ToUnixTimeSeconds()),
            new NumericLeaf($"{root}.usage.PROMPT_CACHE_HIT_TOKEN", hit),
            new NumericLeaf($"{root}.usage.PROMPT_CACHE_MISS_TOKEN", miss),
            new NumericLeaf($"{root}.usage.RESPONSE_TOKEN", response),
        ];
    }

    private static NumericLeaf[] CostBucket(
        int series,
        int bucket,
        DateTimeOffset time,
        decimal cost)
    {
        var root = $"$.data.biz_data.data[0].series[{series}].buckets[{bucket}]";
        return
        [
            new NumericLeaf($"{root}.time", time.ToUnixTimeSeconds()),
            new NumericLeaf($"{root}.cost", cost),
        ];
    }
}
