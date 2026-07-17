using DeepSeekSpendWidget.Probe.Probe;
using DeepSeekSpendWidget.Services;

namespace DeepSeekSpendWidget.Tests;

public sealed class UsageSnapshotConverterTests
{
    private static readonly DateTimeOffset ObservedAt =
        new(2026, 7, 17, 12, 30, 0, TimeSpan.FromHours(8));

    [Fact]
    public void Convert_maps_complete_usage_snapshot_to_widget_snapshot()
    {
        var result = UsageSnapshotConverter.Convert(CompleteSource(), ObservedAt);

        Assert.True(result.IsSuccess);
        Assert.Equal(UsageRefreshFailure.None, result.Failure);
        Assert.Null(result.ErrorCode);
        Assert.NotNull(result.Snapshot);
        Assert.Equal("CNY", result.Snapshot.Currency);
        Assert.Equal(12.84m, result.Snapshot.CurrentBalance);
        Assert.Equal(0m, result.Snapshot.TodayCost);
        Assert.Equal(19.50m, result.Snapshot.MonthCost);
        Assert.Equal(100m, result.Snapshot.TodayInputTokens);
        Assert.Equal(20m, result.Snapshot.TodayOutputTokens);
        Assert.Equal(120m, result.Snapshot.TodayTotalTokens);
        Assert.Equal(ObservedAt, result.Snapshot.ObservedAt);
        Assert.Equal("Asia/Shanghai", result.Snapshot.BillingTimeZone);
    }

    [Theory]
    [InlineData("CurrentBalance")]
    [InlineData("TodayCost")]
    [InlineData("MonthCost")]
    [InlineData("TodayInputTokens")]
    [InlineData("TodayOutputTokens")]
    [InlineData("TodayTotalTokens")]
    public void Convert_returns_adapter_incompatible_when_required_value_is_missing(
        string missingField)
    {
        var source = CompleteSource() with
        {
            CurrentBalance = missingField == "CurrentBalance" ? null : 12.84m,
            TodayCost = missingField == "TodayCost" ? null : 0m,
            MonthCost = missingField == "MonthCost" ? null : 19.50m,
            TodayInputTokens = missingField == "TodayInputTokens" ? null : 100m,
            TodayOutputTokens = missingField == "TodayOutputTokens" ? null : 20m,
            TodayTotalTokens = missingField == "TodayTotalTokens" ? null : 120m,
        };

        AssertAdapterIncompatible(UsageSnapshotConverter.Convert(source, ObservedAt));
    }

    [Theory]
    [InlineData("CurrentBalance")]
    [InlineData("TodayCost")]
    [InlineData("MonthCost")]
    [InlineData("TodayInputTokens")]
    [InlineData("TodayOutputTokens")]
    [InlineData("TodayTotalTokens")]
    public void Convert_returns_adapter_incompatible_instead_of_throwing_for_negative_values(
        string negativeField)
    {
        var source = CompleteSource() with
        {
            CurrentBalance = negativeField == "CurrentBalance" ? -1m : 12.84m,
            TodayCost = negativeField == "TodayCost" ? -1m : 0m,
            MonthCost = negativeField == "MonthCost" ? -1m : 19.50m,
            TodayInputTokens = negativeField == "TodayInputTokens" ? -1m : 100m,
            TodayOutputTokens = negativeField == "TodayOutputTokens" ? -1m : 20m,
            TodayTotalTokens = negativeField == "TodayTotalTokens" ? -1m : 120m,
        };

        AssertAdapterIncompatible(UsageSnapshotConverter.Convert(source, ObservedAt));
    }

    [Fact]
    public void Convert_returns_adapter_incompatible_when_token_arithmetic_is_inconsistent()
    {
        var source = CompleteSource() with { TodayTotalTokens = 121m };

        AssertAdapterIncompatible(UsageSnapshotConverter.Convert(source, ObservedAt));
    }

    [Fact]
    public void Convert_returns_adapter_incompatible_when_missing_sources_is_non_empty()
    {
        var source = CompleteSource() with { MissingSources = ["费用"] };

        AssertAdapterIncompatible(UsageSnapshotConverter.Convert(source, ObservedAt));
    }

    private static DeepSeekUsageSnapshot CompleteSource() => new(
        12.84m,
        0m,
        19.50m,
        100m,
        20m,
        120m,
        []);

    private static void AssertAdapterIncompatible(UsageRefreshResult result)
    {
        Assert.False(result.IsSuccess);
        Assert.Null(result.Snapshot);
        Assert.Equal(UsageRefreshFailure.AdapterIncompatible, result.Failure);
        Assert.Equal("adapter_incompatible", result.ErrorCode);
    }
}

public sealed class RefreshNavigationGateTests
{
    [Fact]
    public void Failed_completion_from_previous_navigation_is_ignored()
    {
        var gate = new RefreshNavigationGate();
        gate.ObserveStarting(42);

        Assert.False(gate.IsCurrentFailure(41, isSuccess: false));
        Assert.True(gate.IsCurrentFailure(42, isSuccess: false));
        Assert.False(gate.IsCurrentFailure(42, isSuccess: true));
    }
}

public sealed class ProductionNavigationPolicyTests
{
    [Theory]
    [InlineData("https://platform.deepseek.com/", true)]
    [InlineData("https://platform.deepseek.com/usage", true)]
    [InlineData("https://platform.deepseek.com/sign_in", true)]
    [InlineData("http://platform.deepseek.com/usage", false)]
    [InlineData("https://api.deepseek.com/usage", false)]
    [InlineData("https://deepseek.com/usage", false)]
    [InlineData("https://platform.deepseek.com.evil.example/usage", false)]
    public void IsAllowed_requires_https_platform_host(string value, bool expected)
    {
        Assert.Equal(expected, ProductionNavigationPolicy.IsAllowed(new Uri(value)));
    }
}

public sealed class ProductionResponsePolicyTests
{
    [Theory]
    [InlineData("https://platform.deepseek.com/api/v0/users/42", 401, true)]
    [InlineData("https://platform.deepseek.com/api/v0/users/42", 403, true)]
    [InlineData("https://platform.deepseek.com/api/v0/usage/by_api_key/amount", 401, true)]
    [InlineData("https://platform.deepseek.com/api/v0/usage/by_api_key/cost", 403, true)]
    [InlineData("https://platform.deepseek.com/auth-api/v0/users/current", 401, true)]
    [InlineData("https://platform.deepseek.com/api/v0/users/42", 200, false)]
    [InlineData("https://platform.deepseek.com/", 403, false)]
    [InlineData("https://platform.deepseek.com/static/app.js", 403, false)]
    [InlineData("https://platform.deepseek.com/api/v0/usage", 403, false)]
    [InlineData("https://platform.deepseek.com/api/v0/users", 403, false)]
    [InlineData("https://platform.deepseek.com/api/v0/users_evil/42", 403, false)]
    [InlineData("https://platform.deepseek.com/api/v0/users/42/details", 403, false)]
    [InlineData("https://api.deepseek.com/api/v0/users/42", 401, false)]
    [InlineData("http://platform.deepseek.com/api/v0/users/42", 401, false)]
    public void IsLoginRequired_requires_verified_platform_endpoint(
        string value,
        int statusCode,
        bool expected)
    {
        Assert.Equal(
            expected,
            ProductionResponsePolicy.IsLoginRequired(new Uri(value), statusCode));
    }
}

public sealed class ProfileDirectoryDeleterTests
{
    [Fact]
    public async Task DeleteAsync_retries_io_failures_until_directory_is_gone()
    {
        var exists = true;
        var attempts = 0;
        var delays = new List<TimeSpan>();
        var deleter = new ProfileDirectoryDeleter(
            (_, recursive) =>
            {
                Assert.True(recursive);
                attempts++;
                if (attempts < 3)
                    throw new IOException("locked");
                exists = false;
            },
            _ => exists,
            (delay, _) =>
            {
                delays.Add(delay);
                return Task.CompletedTask;
            });

        await deleter.DeleteAsync("profile", CancellationToken.None);

        Assert.Equal(3, attempts);
        Assert.Equal(
            [TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(100)],
            delays);
        Assert.False(exists);
    }

    [Fact]
    public async Task DeleteAsync_throws_last_io_failure_after_bounded_retries()
    {
        var attempts = 0;
        var delays = new List<TimeSpan>();
        var expected = new IOException("still locked");
        var deleter = new ProfileDirectoryDeleter(
            (_, _) =>
            {
                attempts++;
                throw expected;
            },
            _ => true,
            (delay, _) =>
            {
                delays.Add(delay);
                return Task.CompletedTask;
            });

        var actual = await Assert.ThrowsAsync<IOException>(
            () => deleter.DeleteAsync("profile", CancellationToken.None));

        Assert.Same(expected, actual);
        Assert.Equal(7, attempts);
        Assert.Equal(
            [50, 100, 200, 400, 800, 1000],
            delays.Select(static delay => (int)delay.TotalMilliseconds));
    }

    [Fact]
    public async Task DeleteAsync_propagates_cancellation_during_backoff()
    {
        var attempts = 0;
        using var cancellation = new CancellationTokenSource();
        var deleter = new ProfileDirectoryDeleter(
            (_, _) =>
            {
                attempts++;
                throw new IOException("locked");
            },
            _ => true,
            (_, token) =>
            {
                cancellation.Cancel();
                return Task.FromCanceled(token);
            });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => deleter.DeleteAsync("profile", cancellation.Token));

        Assert.Equal(1, attempts);
    }

    [Fact]
    public async Task DeleteAsync_rechecks_existence_after_directory_not_found()
    {
        var exists = true;
        var attempts = 0;
        var deleter = new ProfileDirectoryDeleter(
            (_, _) =>
            {
                attempts++;
                if (attempts == 1)
                    throw new DirectoryNotFoundException();
                exists = false;
            },
            _ => exists,
            (_, _) => Task.CompletedTask);

        await deleter.DeleteAsync("profile", CancellationToken.None);

        Assert.Equal(2, attempts);
        Assert.False(exists);
    }

    [Fact]
    public async Task DeleteAsync_does_not_retry_non_io_exception()
    {
        var attempts = 0;
        var delays = 0;
        var deleter = new ProfileDirectoryDeleter(
            (_, _) =>
            {
                attempts++;
                throw new InvalidOperationException("unexpected");
            },
            _ => true,
            (_, _) =>
            {
                delays++;
                return Task.CompletedTask;
            });

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => deleter.DeleteAsync("profile", CancellationToken.None));

        Assert.Equal(1, attempts);
        Assert.Equal(0, delays);
    }
}

public sealed class ProductionProfileDeletionValidatorTests
{
    private static readonly string LocalAppData =
        Path.GetFullPath(@"C:\Users\tester\AppData\Local");
    private static readonly string WidgetRoot =
        Path.Combine(LocalAppData, "DeepSeekSpendWidget");
    private static readonly string ProductionRoot =
        Path.Combine(WidgetRoot, "WebView2");

    [Fact]
    public void IsSafe_rejects_reparse_point_in_parent_chain_and_checks_boundary()
    {
        var inspected = new List<string>();
        var attributes = Directories(
            LocalAppData,
            WidgetRoot,
            ProductionRoot);
        attributes[WidgetRoot] |= FileAttributes.ReparsePoint;
        var validator = Validator(
            attributes,
            getAttributes: path =>
            {
                inspected.Add(path);
                return attributes[path];
            });

        Assert.False(validator.IsSafe(ProductionRoot));
        Assert.Contains(LocalAppData, inspected, StringComparer.OrdinalIgnoreCase);
        Assert.Contains(WidgetRoot, inspected, StringComparer.OrdinalIgnoreCase);
        Assert.Contains(ProductionRoot, inspected, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void IsSafe_rejects_reparse_point_inside_profile()
    {
        var cacheLink = Path.Combine(ProductionRoot, "CacheLink");
        var attributes = Directories(
            LocalAppData,
            WidgetRoot,
            ProductionRoot,
            cacheLink);
        attributes[cacheLink] |= FileAttributes.ReparsePoint;
        var validator = Validator(
            attributes,
            children: path => string.Equals(
                path,
                ProductionRoot,
                StringComparison.OrdinalIgnoreCase)
                ? [cacheLink]
                : []);

        Assert.False(validator.IsSafe(ProductionRoot));
    }

    [Fact]
    public void IsSafe_accepts_canonical_profile_with_safe_ancestors_and_contents()
    {
        var cache = Path.Combine(ProductionRoot, "Cache");
        var attributes = Directories(
            LocalAppData,
            WidgetRoot,
            ProductionRoot,
            cache);
        var validator = Validator(
            attributes,
            children: path => string.Equals(
                path,
                ProductionRoot,
                StringComparison.OrdinalIgnoreCase)
                ? [cache]
                : []);

        Assert.True(validator.IsSafe(ProductionRoot));
    }

    [Fact]
    public void Constructor_rejects_production_root_that_is_not_exact_expected_path()
    {
        var wrongRoot = Path.Combine(WidgetRoot, "WebView2-Probe");

        Assert.Throws<ArgumentException>(() => new ProductionProfileDeletionValidator(
            LocalAppData,
            wrongRoot,
            _ => true,
            _ => FileAttributes.Directory,
            _ => []));
    }

    private static ProductionProfileDeletionValidator Validator(
        Dictionary<string, FileAttributes> attributes,
        Func<string, FileAttributes>? getAttributes = null,
        Func<string, IEnumerable<string>>? children = null)
    {
        return new ProductionProfileDeletionValidator(
            LocalAppData,
            ProductionRoot,
            path => attributes.ContainsKey(path),
            getAttributes ?? (path => attributes[path]),
            children ?? (_ => []));
    }

    private static Dictionary<string, FileAttributes> Directories(
        params string[] paths)
    {
        return paths.ToDictionary(
            static path => path,
            static _ => FileAttributes.Directory,
            StringComparer.OrdinalIgnoreCase);
    }
}
