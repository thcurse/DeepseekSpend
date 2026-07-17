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
    private readonly Func<Task>? _pumpExitBarrier;
    private readonly Action? _beforeDelayCancellation;

    private WidgetSnapshot? _currentSnapshot;
    private RefreshState _state = RefreshState.Initial;
    private DateTimeOffset? _lastSuccessfulAt;
    private TimeSpan _nextAutomaticDelay = NormalRefreshInterval;
    private CancellationTokenSource? _activeDelayCancellation;
    private RefreshPump? _refreshPump;
    private Task? _periodicLoop;
    private bool _refreshPending;
    private bool _initialized;
    private bool _started;
    private bool _disposed;

    internal RefreshCoordinator(
        IUsageRefreshSource source,
        IWidgetStateStore store,
        IRefreshDelay delay,
        Func<Task>? pumpExitBarrier = null,
        Action? beforeDelayCancellation = null)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _delay = delay ?? throw new ArgumentNullException(nameof(delay));
        _pumpExitBarrier = pumpExitBarrier;
        _beforeDelayCancellation = beforeDelayCancellation;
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
            InvokeSafely(SnapshotChanged, snapshot);
        InvokeSafely(StateChanged, state);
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
        lock (_sync)
        {
            ThrowIfDisposed();
            EnsureInitialized();
            refreshTask = RequestRefreshLocked();
            CancelActiveDelayLocked();
        }
        await refreshTask.WaitAsync(cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        Task? periodicLoop;
        Task? refreshPump;
        Exception? cancellationException = null;
        lock (_sync)
        {
            if (_disposed)
                return;
            _disposed = true;
            periodicLoop = _periodicLoop;
            refreshPump = _refreshPump?.Task;
            TryCancelLocked(CancelActiveDelayLocked, ref cancellationException);
            TryCancelLocked(_lifetime.Cancel, ref cancellationException);
        }

        try
        {
            await IgnoreLifetimeCancellationAsync(periodicLoop);
            await IgnoreLifetimeCancellationAsync(refreshPump);
        }
        finally
        {
            _lifetime.Dispose();
        }

        if (cancellationException is not null)
            throw cancellationException;
    }

    private async Task RunPeriodicLoopAsync()
    {
        try
        {
            await RequestRefreshForLoopAsync();
            while (true)
            {
                _lifetime.Token.ThrowIfCancellationRequested();
                Task? activeRefresh;
                CancellationTokenSource? delayCancellation = null;
                TimeSpan nextDelay = default;
                lock (_sync)
                {
                    activeRefresh = _refreshPump?.Task;
                    if (activeRefresh is null)
                    {
                        nextDelay = _nextAutomaticDelay;
                        delayCancellation = CancellationTokenSource.CreateLinkedTokenSource(
                            _lifetime.Token);
                        _activeDelayCancellation = delayCancellation;
                    }
                }

                if (activeRefresh is not null)
                {
                    await activeRefresh;
                    continue;
                }

                var registeredDelay = delayCancellation!;
                try
                {
                    await _delay.DelayAsync(nextDelay, registeredDelay.Token);
                }
                catch (OperationCanceledException) when (!_lifetime.IsCancellationRequested)
                {
                    Task? manualRefresh;
                    lock (_sync)
                        manualRefresh = _refreshPump?.Task;
                    if (manualRefresh is not null)
                        await manualRefresh;
                    continue;
                }
                finally
                {
                    lock (_sync)
                    {
                        if (ReferenceEquals(_activeDelayCancellation, registeredDelay))
                            _activeDelayCancellation = null;
                    }
                    registeredDelay.Dispose();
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
        var pump = _refreshPump;
        if (pump is null)
        {
            pump = new RefreshPump();
            _refreshPump = pump;
            pump.Task = RunRefreshPumpAsync(pump);
        }
        return pump.Task;
    }

    private async Task RunRefreshPumpAsync(RefreshPump pump)
    {
        await Task.Yield();
        try
        {
            while (true)
            {
                var exit = false;
                lock (_sync)
                {
                    if (!_refreshPending)
                    {
                        if (ReferenceEquals(_refreshPump, pump))
                            _refreshPump = null;
                        exit = true;
                    }
                    else
                        _refreshPending = false;
                }

                if (exit)
                {
                    if (_pumpExitBarrier is not null)
                        await _pumpExitBarrier();
                    return;
                }

                await RefreshOnceAsync(_lifetime.Token);
            }
        }
        finally
        {
            lock (_sync)
            {
                if (ReferenceEquals(_refreshPump, pump))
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
        InvokeSafely(SnapshotChanged, snapshot);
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
        InvokeSafely(StateChanged, state);
    }

    private void CancelActiveDelayLocked()
    {
        if (_activeDelayCancellation is null)
            return;
        _beforeDelayCancellation?.Invoke();
        _activeDelayCancellation.Cancel();
    }

    private static void TryCancelLocked(Action cancellation, ref Exception? exception)
    {
        try
        {
            cancellation();
        }
        catch (Exception cancellationException)
        {
            exception = exception is null
                ? cancellationException
                : new AggregateException(exception, cancellationException);
        }
    }

    private static void InvokeSafely<T>(Action<T>? subscribers, T value)
    {
        if (subscribers is null)
            return;
        foreach (Action<T> subscriber in subscribers.GetInvocationList())
        {
            try
            {
                subscriber(value);
            }
            catch
            {
            }
        }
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

    private sealed class RefreshPump
    {
        internal Task Task { get; set; } = Task.CompletedTask;
    }
}
