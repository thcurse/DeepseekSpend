using DeepSeekSpendWidget.Models;

namespace DeepSeekSpendWidget.Services;

internal sealed class RefreshCoordinator : IAsyncDisposable
{
    private static readonly TimeSpan NormalRefreshInterval = TimeSpan.FromMinutes(1);

    private readonly IUsageRefreshSource _source;
    private readonly IWidgetStateStore _store;
    private readonly IRefreshDelay _delay;
    private readonly RetrySchedule _retrySchedule = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly object _sync = new();

    private WidgetSnapshot? _currentSnapshot;
    private RefreshState _state = RefreshState.Initial;
    private DateTimeOffset? _lastSuccessfulAt;
    private TimeSpan _nextAutomaticDelay = NormalRefreshInterval;
    private CancellationTokenSource? _activeDelayCancellation;
    private Task? _refreshPump;
    private Task? _periodicLoop;
    private bool _refreshPending;
    private bool _initialized;
    private bool _started;
    private bool _disposed;

    internal RefreshCoordinator(
        IUsageRefreshSource source,
        IWidgetStateStore store,
        IRefreshDelay delay)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _delay = delay ?? throw new ArgumentNullException(nameof(delay));
    }

    internal event Action<WidgetSnapshot>? SnapshotChanged;

    internal event Action<RefreshState>? StateChanged;

    internal WidgetSnapshot? CurrentSnapshot
    {
        get { lock (_sync) return _currentSnapshot; }
    }

    internal RefreshState State
    {
        get { lock (_sync) return _state; }
    }

    internal DateTimeOffset? LastSuccessfulAt
    {
        get { lock (_sync) return _lastSuccessfulAt; }
    }

    internal TimeSpan RetryDelay
    {
        get { lock (_sync) return _retrySchedule.Current; }
    }

    internal async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        lock (_sync)
        {
            ThrowIfDisposed();
            if (_initialized)
                throw new InvalidOperationException("The refresh coordinator is already initialized.");
        }

        var storedState = await _store.LoadAsync(cancellationToken);
        WidgetSnapshot? snapshot;
        RefreshState state;
        lock (_sync)
        {
            ThrowIfDisposed();
            _initialized = true;
            _currentSnapshot = storedState.Snapshot;
            _lastSuccessfulAt = storedState.Snapshot?.ObservedAt;
            _state = storedState.Snapshot is null ? RefreshState.Initial : RefreshState.Stale;
            snapshot = _currentSnapshot;
            state = _state;
        }

        if (snapshot is not null)
            SnapshotChanged?.Invoke(snapshot);
        StateChanged?.Invoke(state);
    }

    internal void Start()
    {
        lock (_sync)
        {
            ThrowIfDisposed();
            EnsureInitialized();
            if (_started)
                return;
            _started = true;
            _periodicLoop = RunPeriodicLoopAsync();
        }
    }

    internal async Task RefreshNowAsync(CancellationToken cancellationToken = default)
    {
        Task refreshTask;
        CancellationTokenSource? delayCancellation;
        lock (_sync)
        {
            ThrowIfDisposed();
            EnsureInitialized();
            refreshTask = RequestRefreshLocked();
            delayCancellation = _activeDelayCancellation;
        }

        delayCancellation?.Cancel();
        await refreshTask.WaitAsync(cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        Task? periodicLoop;
        Task? refreshPump;
        CancellationTokenSource? delayCancellation;
        lock (_sync)
        {
            if (_disposed)
                return;
            _disposed = true;
            periodicLoop = _periodicLoop;
            refreshPump = _refreshPump;
            delayCancellation = _activeDelayCancellation;
        }

        _lifetime.Cancel();
        delayCancellation?.Cancel();

        try
        {
            await IgnoreLifetimeCancellationAsync(periodicLoop);
            await IgnoreLifetimeCancellationAsync(refreshPump);
        }
        finally
        {
            delayCancellation?.Dispose();
            _lifetime.Dispose();
        }
    }

    private async Task RunPeriodicLoopAsync()
    {
        try
        {
            await RequestRefreshForLoopAsync();
            while (true)
            {
                _lifetime.Token.ThrowIfCancellationRequested();
                CancellationTokenSource delayCancellation;
                TimeSpan nextDelay;
                lock (_sync)
                {
                    nextDelay = _nextAutomaticDelay;
                    delayCancellation = CancellationTokenSource.CreateLinkedTokenSource(
                        _lifetime.Token);
                    _activeDelayCancellation = delayCancellation;
                }

                try
                {
                    await _delay.DelayAsync(nextDelay, delayCancellation.Token);
                }
                catch (OperationCanceledException) when (!_lifetime.IsCancellationRequested)
                {
                    Task? manualRefresh;
                    lock (_sync)
                        manualRefresh = _refreshPump;
                    if (manualRefresh is not null)
                        await manualRefresh;
                    continue;
                }
                finally
                {
                    lock (_sync)
                    {
                        if (ReferenceEquals(_activeDelayCancellation, delayCancellation))
                            _activeDelayCancellation = null;
                    }
                    delayCancellation.Dispose();
                }

                await RequestRefreshForLoopAsync();
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
    }

    private async Task RequestRefreshForLoopAsync()
    {
        Task refreshTask;
        lock (_sync)
            refreshTask = RequestRefreshLocked();
        await refreshTask;
    }

    private Task RequestRefreshLocked()
    {
        _refreshPending = true;
        if (_refreshPump is null || _refreshPump.IsCompleted)
            _refreshPump = RunRefreshPumpAsync();
        return _refreshPump;
    }

    private async Task RunRefreshPumpAsync()
    {
        await Task.Yield();
        try
        {
            while (true)
            {
                lock (_sync)
                {
                    if (!_refreshPending)
                        return;
                    _refreshPending = false;
                }

                await RefreshOnceAsync(_lifetime.Token);
            }
        }
        finally
        {
            lock (_sync)
            {
                if (_refreshPending && !_lifetime.IsCancellationRequested)
                    _refreshPump = RunRefreshPumpAsync();
                else
                    _refreshPump = null;
            }
        }
    }

    private async Task RefreshOnceAsync(CancellationToken cancellationToken)
    {
        PublishState(RefreshState.Refreshing);

        UsageRefreshResult result;
        try
        {
            result = await _source.RefreshAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            PublishTransientFailure();
            return;
        }

        if (!result.IsSuccess)
        {
            PublishFailure(result.Failure);
            return;
        }

        var snapshot = result.Snapshot!;
        try
        {
            await _store.SaveSnapshotAsync(snapshot, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            PublishTransientFailure();
            return;
        }

        lock (_sync)
        {
            _currentSnapshot = snapshot;
            _lastSuccessfulAt = snapshot.ObservedAt;
            _retrySchedule.Reset();
            _nextAutomaticDelay = NormalRefreshInterval;
        }
        SnapshotChanged?.Invoke(snapshot);
        PublishState(RefreshState.Fresh);
    }

    private void PublishFailure(UsageRefreshFailure failure)
    {
        RefreshState state;
        lock (_sync)
        {
            switch (failure)
            {
                case UsageRefreshFailure.LoginRequired:
                    state = RefreshState.LoginRequired;
                    _nextAutomaticDelay = Timeout.InfiniteTimeSpan;
                    break;
                case UsageRefreshFailure.AdapterIncompatible:
                    state = RefreshState.AdapterIncompatible;
                    _nextAutomaticDelay = Timeout.InfiniteTimeSpan;
                    break;
                case UsageRefreshFailure.Timeout:
                case UsageRefreshFailure.Network:
                default:
                    state = RefreshState.Stale;
                    _nextAutomaticDelay = _retrySchedule.NextFailure();
                    break;
            }
        }
        PublishState(state);
    }

    private void PublishTransientFailure()
    {
        lock (_sync)
            _nextAutomaticDelay = _retrySchedule.NextFailure();
        PublishState(RefreshState.Stale);
    }

    private void PublishState(RefreshState state)
    {
        lock (_sync)
            _state = state;
        StateChanged?.Invoke(state);
    }

    private async Task IgnoreLifetimeCancellationAsync(Task? task)
    {
        if (task is null)
            return;
        try
        {
            await task;
        }
        catch (OperationCanceledException exception)
            when (exception.CancellationToken == _lifetime.Token)
        {
        }
    }

    private void EnsureInitialized()
    {
        if (!_initialized)
            throw new InvalidOperationException("InitializeAsync must complete before refreshing.");
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}
