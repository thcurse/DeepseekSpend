using System.Text.RegularExpressions;

namespace DeepSeekSpendWidget.Probe.Probe;

internal static class DeepSeekUsageSnapshotAdapter
{
    private const string WalletEndpointPrefix = "/api/v0/users/";
    private const string TokenEndpointSuffix = "/api/v0/usage/by_api_key/amount";
    private const string CostEndpointSuffix = "/api/v0/usage/by_api_key/cost";

    private const string NormalBalancePath =
        "$.data.biz_data.normal_wallets[0].balance";
    private const string BonusBalancePath =
        "$.data.biz_data.bonus_wallets[0].balance";
    private const string WalletMonthCostPath =
        "$.data.biz_data.monthly_costs[0].amount";

    private static readonly Regex TokenTimePath = new(
        @"^(?<root>\$\.data\.biz_data\.series\[\d+\]\.buckets\[\d+\])\.time$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex CostTimePath = new(
        @"^(?<root>\$\.data\.biz_data\.data\[0\]\.series\[\d+\]\.buckets\[\d+\])\.time$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly TimeZoneInfo ShanghaiTimeZone =
        TimeZoneInfo.FindSystemTimeZoneById("China Standard Time");

    internal static DeepSeekUsageSnapshot Build(
        IReadOnlyList<ResponseCandidate> candidates,
        DateTimeOffset now)
    {
        var shanghaiNow = TimeZoneInfo.ConvertTime(now, ShanghaiTimeZone);
        var today = DateOnly.FromDateTime(shanghaiNow.DateTime);

        var wallet = candidates
            .Where(IsWalletCandidate)
            .OrderByDescending(static candidate => candidate.ObservedAt)
            .FirstOrDefault();
        var walletValues = wallet is null
            ? null
            : BuildValueLookup(wallet.Projection.NumericLeaves);

        var normalBalance = GetValue(walletValues, NormalBalancePath);
        var bonusBalance = GetValue(walletValues, BonusBalancePath);
        decimal? currentBalance = normalBalance.HasValue || bonusBalance.HasValue
            ? normalBalance.GetValueOrDefault() + bonusBalance.GetValueOrDefault()
            : null;
        var walletMonthCost = GetValue(walletValues, WalletMonthCostPath);

        var cost = LatestCandidate(candidates, CostEndpointSuffix);
        var (todayCost, bucketMonthCost) = AggregateCosts(cost, today);
        var monthCost = walletMonthCost ?? bucketMonthCost;

        var token = LatestCandidate(candidates, TokenEndpointSuffix);
        var (todayInput, todayOutput, todayTotal) = AggregateTokens(token, today);

        var missingSources = new List<string>(3);
        if (!currentBalance.HasValue)
        {
            missingSources.Add("钱包");
        }

        if (!todayCost.HasValue || !monthCost.HasValue)
        {
            missingSources.Add("费用");
        }

        if (!todayInput.HasValue || !todayOutput.HasValue || !todayTotal.HasValue)
        {
            missingSources.Add("Token");
        }

        return new DeepSeekUsageSnapshot(
            currentBalance,
            todayCost,
            monthCost,
            todayInput,
            todayOutput,
            todayTotal,
            missingSources);
    }

    private static ResponseCandidate? LatestCandidate(
        IEnumerable<ResponseCandidate> candidates,
        string endpointSuffix)
    {
        return candidates
            .Where(candidate => candidate.EndpointPath.EndsWith(
                endpointSuffix,
                StringComparison.Ordinal))
            .OrderByDescending(static candidate => candidate.ObservedAt)
            .FirstOrDefault();
    }

    private static bool IsWalletCandidate(ResponseCandidate candidate)
    {
        return IsWalletEndpoint(candidate.EndpointPath)
            && candidate.Projection.NumericLeaves.Any(static leaf =>
                leaf.JsonPath.Contains(".normal_wallets[", StringComparison.Ordinal)
                || leaf.JsonPath.Contains(".bonus_wallets[", StringComparison.Ordinal)
                || leaf.JsonPath.Contains(".monthly_costs[", StringComparison.Ordinal));
    }

    private static bool IsWalletEndpoint(string endpointPath)
    {
        var suffixStart = endpointPath.LastIndexOf(
            WalletEndpointPrefix,
            StringComparison.Ordinal);
        if (suffixStart < 0)
        {
            return false;
        }

        var idStart = suffixStart + WalletEndpointPrefix.Length;
        return idStart < endpointPath.Length
            && endpointPath.IndexOf('/', idStart) < 0;
    }

    private static (
        decimal? TodayInput,
        decimal? TodayOutput,
        decimal? TodayTotal) AggregateTokens(
            ResponseCandidate? candidate,
            DateOnly today)
    {
        if (candidate is null)
        {
            return (null, null, null);
        }

        var values = BuildValueLookup(candidate.Projection.NumericLeaves);
        var input = 0m;
        var output = 0m;
        var found = false;

        foreach (var (path, time) in values)
        {
            var match = TokenTimePath.Match(path);
            if (!match.Success || !IsOnDate(time, today))
            {
                continue;
            }

            var root = match.Groups["root"].Value;
            var hit = GetValue(values, $"{root}.usage.PROMPT_CACHE_HIT_TOKEN");
            var miss = GetValue(values, $"{root}.usage.PROMPT_CACHE_MISS_TOKEN");
            var response = GetValue(values, $"{root}.usage.RESPONSE_TOKEN");
            if (!hit.HasValue && !miss.HasValue && !response.HasValue)
            {
                continue;
            }

            input += hit.GetValueOrDefault() + miss.GetValueOrDefault();
            output += response.GetValueOrDefault();
            found = true;
        }

        return found
            ? (input, output, input + output)
            : (null, null, null);
    }

    private static (decimal? TodayCost, decimal? MonthCost) AggregateCosts(
        ResponseCandidate? candidate,
        DateOnly today)
    {
        if (candidate is null)
        {
            return (null, null);
        }

        var values = BuildValueLookup(candidate.Projection.NumericLeaves);
        var todayCost = 0m;
        var monthCost = 0m;
        var foundToday = false;
        var foundMonth = false;

        foreach (var (path, time) in values)
        {
            var match = CostTimePath.Match(path);
            if (!match.Success || !TryGetShanghaiDate(time, out var bucketDate))
            {
                continue;
            }

            var cost = GetValue(values, $"{match.Groups["root"].Value}.cost");
            if (!cost.HasValue
                || bucketDate.Year != today.Year
                || bucketDate.Month != today.Month)
            {
                continue;
            }

            monthCost += cost.Value;
            foundMonth = true;
            if (bucketDate == today)
            {
                todayCost += cost.Value;
                foundToday = true;
            }
        }

        return (
            foundToday ? todayCost : null,
            foundMonth ? monthCost : null);
    }

    private static Dictionary<string, decimal> BuildValueLookup(
        IReadOnlyList<NumericLeaf> leaves)
    {
        var values = new Dictionary<string, decimal>(StringComparer.Ordinal);
        foreach (var leaf in leaves)
        {
            values[leaf.JsonPath] = leaf.Value;
        }

        return values;
    }

    private static decimal? GetValue(
        IReadOnlyDictionary<string, decimal>? values,
        string path)
    {
        return values is not null && values.TryGetValue(path, out var value)
            ? value
            : null;
    }

    private static bool IsOnDate(decimal unixSeconds, DateOnly date)
    {
        return TryGetShanghaiDate(unixSeconds, out var bucketDate)
            && bucketDate == date;
    }

    private static bool TryGetShanghaiDate(
        decimal unixSeconds,
        out DateOnly date)
    {
        date = default;
        if (decimal.Truncate(unixSeconds) != unixSeconds
            || unixSeconds < long.MinValue
            || unixSeconds > long.MaxValue)
        {
            return false;
        }

        try
        {
            var timestamp = DateTimeOffset.FromUnixTimeSeconds(
                decimal.ToInt64(unixSeconds));
            var shanghaiTime = TimeZoneInfo.ConvertTime(timestamp, ShanghaiTimeZone);
            date = DateOnly.FromDateTime(shanghaiTime.DateTime);
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }
}
