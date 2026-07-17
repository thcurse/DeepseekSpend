using DeepSeekSpendWidget.Models;

namespace DeepSeekSpendWidget.Services;

internal enum UsageRefreshFailure
{
    None,
    LoginRequired,
    AdapterIncompatible,
    Timeout,
    Network,
}

internal sealed record UsageRefreshResult(
    WidgetSnapshot? Snapshot,
    UsageRefreshFailure Failure,
    string? ErrorCode)
{
    internal bool IsSuccess => Snapshot is not null && Failure == UsageRefreshFailure.None;

    internal static UsageRefreshResult Success(WidgetSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return new UsageRefreshResult(snapshot, UsageRefreshFailure.None, null);
    }

    internal static UsageRefreshResult Failed(UsageRefreshFailure failure)
    {
        var errorCode = failure switch
        {
            UsageRefreshFailure.LoginRequired => "login_required",
            UsageRefreshFailure.AdapterIncompatible => "adapter_incompatible",
            UsageRefreshFailure.Timeout => "refresh_timeout",
            UsageRefreshFailure.Network => "network_error",
            _ => throw new ArgumentOutOfRangeException(
                nameof(failure), failure, "A failure result requires a failure kind."),
        };

        return new UsageRefreshResult(null, failure, errorCode);
    }
}
