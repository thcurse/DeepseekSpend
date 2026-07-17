using DeepSeekSpendWidget.Models;
using DeepSeekSpendWidget.Storage;

namespace DeepSeekSpendWidget.Services;

internal interface IUsageRefreshSource
{
    Task<UsageRefreshResult> RefreshAsync(CancellationToken cancellationToken);
}

internal interface IWidgetStateStore
{
    Task<StoredState> LoadAsync(CancellationToken cancellationToken);

    Task SaveSnapshotAsync(WidgetSnapshot snapshot, CancellationToken cancellationToken);
}

internal interface IRefreshDelay
{
    Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken);
}

internal sealed class RefreshDelay : IRefreshDelay
{
    public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken) =>
        Task.Delay(delay, cancellationToken);
}
