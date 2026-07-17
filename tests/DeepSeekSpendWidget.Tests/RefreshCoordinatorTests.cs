using DeepSeekSpendWidget.Models;
using DeepSeekSpendWidget.Services;
using DeepSeekSpendWidget.Storage;

namespace DeepSeekSpendWidget.Tests;

public sealed class RefreshCoordinatorTests
{
    [Fact]
    public async Task Initialize_publishes_cached_snapshot_as_stale_without_refreshing()
    {
        var cached = Snapshot(1, 10);
        var source = new FakeSource();
        var coordinator = Coordinator(source, new FakeStore(cached), new FakeDelay());
        var published = new List<WidgetSnapshot>();
        coordinator.SnapshotChanged += published.Add;

        await coordinator.InitializeAsync(TestContext.Current.CancellationToken);

        Assert.Same(cached, coordinator.CurrentSnapshot);
        Assert.Equal(RefreshState.Stale, coordinator.State);
        Assert.Equal(cached.ObservedAt, coordinator.LastSuccessfulAt);
        Assert.Equal([cached], published);
        Assert.Equal(0, source.CallCount);
        await coordinator.DisposeAsync();
    }

    [Fact]
    public async Task Initialize_without_cache_remains_initial_and_does_not_invent_values()
    {
        var coordinator = Coordinator(new FakeSource(), new FakeStore(), new FakeDelay());

        await coordinator.InitializeAsync(TestContext.Current.CancellationToken);

        Assert.Null(coordinator.CurrentSnapshot);
        Assert.Null(coordinator.LastSuccessfulAt);
        Assert.Equal(RefreshState.Initial, coordinator.State);
        await coordinator.DisposeAsync();
    }

    [Fact]
    public async Task Successful_refresh_saves_before_publishing_and_resets_retry()
    {
        var fresh = Snapshot(2, 20);
        var source = new FakeSource(UsageRefreshResult.Success(fresh));
        var store = new FakeStore();
        var coordinator = Coordinator(source, store, new FakeDelay());
        var states = new List<RefreshState>();
        var savedWhenPublished = false;
        coordinator.StateChanged += states.Add;
        coordinator.SnapshotChanged += snapshot =>
            savedWhenPublished = store.SavedSnapshots.Contains(snapshot);
        await coordinator.InitializeAsync(TestContext.Current.CancellationToken);

        await coordinator.RefreshNowAsync(TestContext.Current.CancellationToken);

        Assert.True(savedWhenPublished);
        Assert.Same(fresh, coordinator.CurrentSnapshot);
        Assert.Equal(fresh.ObservedAt, coordinator.LastSuccessfulAt);
        Assert.Equal(RefreshState.Fresh, coordinator.State);
        Assert.Contains(RefreshState.Refreshing, states);
        Assert.Equal(TimeSpan.FromMinutes(1), coordinator.RetryDelay);
        await coordinator.DisposeAsync();
    }

    [Fact]
    public async Task Failed_save_preserves_cached_snapshot_and_does_not_publish_fresh_snapshot()
    {
        var cached = Snapshot(1, 10);
        var fresh = Snapshot(2, 20);
        var store = new FakeStore(cached) { SaveException = new IOException("disk full") };
        var coordinator = Coordinator(
            new FakeSource(UsageRefreshResult.Success(fresh)), store, new FakeDelay());
        var published = new List<WidgetSnapshot>();
        coordinator.SnapshotChanged += published.Add;
        await coordinator.InitializeAsync(TestContext.Current.CancellationToken);
        published.Clear();

        await coordinator.RefreshNowAsync(TestContext.Current.CancellationToken);

        Assert.Same(cached, coordinator.CurrentSnapshot);
        Assert.Empty(published);
        Assert.Equal(RefreshState.Stale, coordinator.State);
        await coordinator.DisposeAsync();
    }

    [Theory]
    [InlineData("Network", "Stale")]
    [InlineData("Timeout", "Stale")]
    [InlineData("LoginRequired", "LoginRequired")]
    [InlineData("AdapterIncompatible", "AdapterIncompatible")]
    public async Task Refresh_failure_preserves_cache_maps_state_and_does_not_save(
        string failureName,
        string expectedStateName)
    {
        var failure = Enum.Parse<UsageRefreshFailure>(failureName);
        var expectedState = Enum.Parse<RefreshState>(expectedStateName);
        var cached = Snapshot(1, 10);
        var store = new FakeStore(cached);
        var coordinator = Coordinator(
            new FakeSource(UsageRefreshResult.Failed(failure)), store, new FakeDelay());
        await coordinator.InitializeAsync(TestContext.Current.CancellationToken);

        await coordinator.RefreshNowAsync(TestContext.Current.CancellationToken);

        Assert.Same(cached, coordinator.CurrentSnapshot);
        Assert.Empty(store.SavedSnapshots);
        Assert.Equal(expectedState, coordinator.State);
        await coordinator.DisposeAsync();
    }

    [Fact]
    public async Task Concurrent_manual_requests_coalesce_to_one_follow_up_refresh()
    {
        var firstStarted = NewSignal();
        var releaseFirst = NewSignal();
        var sourceCallNumber = 0;
        var source = new FakeSource(async cancellationToken =>
        {
            if (sourceCallNumber++ == 0)
            {
                firstStarted.TrySetResult();
                await releaseFirst.Task.WaitAsync(cancellationToken);
            }
            return UsageRefreshResult.Success(Snapshot(sourceCallNumber, sourceCallNumber));
        });
        var coordinator = Coordinator(source, new FakeStore(), new FakeDelay());
        await coordinator.InitializeAsync(TestContext.Current.CancellationToken);

        var first = coordinator.RefreshNowAsync(TestContext.Current.CancellationToken);
        await firstStarted.Task.WaitAsync(TestContext.Current.CancellationToken);
        var second = coordinator.RefreshNowAsync(TestContext.Current.CancellationToken);
        var third = coordinator.RefreshNowAsync(TestContext.Current.CancellationToken);
        releaseFirst.TrySetResult();
        await Task.WhenAll(first, second, third);

        Assert.Equal(2, source.CallCount);
        await coordinator.DisposeAsync();
    }

    [Fact]
    public async Task Periodic_loop_uses_backoff_and_success_returns_to_one_minute()
    {
        var source = new FakeSource(
            UsageRefreshResult.Failed(UsageRefreshFailure.Network),
            UsageRefreshResult.Failed(UsageRefreshFailure.Timeout),
            UsageRefreshResult.Success(Snapshot(3, 30)));
        var delay = new FakeDelay();
        var coordinator = Coordinator(source, new FakeStore(), delay);
        await coordinator.InitializeAsync(TestContext.Current.CancellationToken);

        coordinator.Start();
        await delay.WaitForCountAsync(1);
        Assert.Equal(TimeSpan.FromMinutes(1), delay.Requests[0].Delay);
        delay.Requests[0].Complete();
        await delay.WaitForCountAsync(2);
        Assert.Equal(TimeSpan.FromMinutes(2), delay.Requests[1].Delay);
        delay.Requests[1].Complete();
        await delay.WaitForCountAsync(3);
        Assert.Equal(TimeSpan.FromMinutes(1), delay.Requests[2].Delay);

        await coordinator.DisposeAsync();
        Assert.True(delay.Requests[2].IsCanceled);
    }

    [Fact]
    public async Task Manual_refresh_interrupts_current_backoff()
    {
        var source = new FakeSource(
            UsageRefreshResult.Failed(UsageRefreshFailure.Network),
            UsageRefreshResult.Success(Snapshot(2, 20)));
        var delay = new FakeDelay();
        var coordinator = Coordinator(source, new FakeStore(), delay);
        await coordinator.InitializeAsync(TestContext.Current.CancellationToken);
        coordinator.Start();
        await delay.WaitForCountAsync(1);

        await coordinator.RefreshNowAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, source.CallCount);
        Assert.True(delay.Requests[0].IsCanceled);
        Assert.Equal(RefreshState.Fresh, coordinator.State);
        await coordinator.DisposeAsync();
    }

    [Fact]
    public async Task Dispose_does_not_swallow_cancellation_from_an_unrelated_token()
    {
        using var unrelatedCancellation = new CancellationTokenSource();
        unrelatedCancellation.Cancel();
        var source = new FakeSource(_ => Task.FromCanceled<UsageRefreshResult>(
            unrelatedCancellation.Token));
        var coordinator = Coordinator(source, new FakeStore(), new FakeDelay());
        await coordinator.InitializeAsync(TestContext.Current.CancellationToken);
        coordinator.Start();
        while (source.CallCount == 0)
            await Task.Yield();

        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => coordinator.DisposeAsync().AsTask());

        Assert.Equal(unrelatedCancellation.Token, exception.CancellationToken);
    }

    [Fact]
    public async Task Request_during_pump_exit_awaits_the_new_refresh_generation()
    {
        var exitEntered = NewSignal();
        var releaseExit = NewSignal();
        var secondStarted = NewSignal();
        var releaseSecond = NewSignal();
        var exitCount = 0;
        var sourceCall = 0;
        var source = new FakeSource(async cancellationToken =>
        {
            if (sourceCall++ == 1)
            {
                secondStarted.TrySetResult();
                await releaseSecond.Task.WaitAsync(cancellationToken);
            }
            return UsageRefreshResult.Success(Snapshot(sourceCall, sourceCall));
        });
        var coordinator = new RefreshCoordinator(
            source,
            new FakeStore(),
            new FakeDelay(),
            async () =>
            {
                if (Interlocked.Increment(ref exitCount) != 1)
                    return;
                exitEntered.TrySetResult();
                await releaseExit.Task;
            });
        await coordinator.InitializeAsync(TestContext.Current.CancellationToken);

        var first = coordinator.RefreshNowAsync(TestContext.Current.CancellationToken);
        await exitEntered.Task.WaitAsync(TestContext.Current.CancellationToken);
        var second = coordinator.RefreshNowAsync(TestContext.Current.CancellationToken);
        releaseExit.TrySetResult();
        await first;
        await secondStarted.Task.WaitAsync(TestContext.Current.CancellationToken);

        var prematureCompletion = await Task.WhenAny(
            second,
            Task.Delay(100, TestContext.Current.CancellationToken));
        Assert.NotSame(second, prematureCompletion);
        releaseSecond.TrySetResult();
        await second;
        Assert.Equal(2, source.CallCount);
        await coordinator.DisposeAsync();
    }

    [Fact]
    public async Task Throwing_event_handler_does_not_block_other_handlers_or_future_refreshes()
    {
        var cached = Snapshot(1, 10);
        var source = new FakeSource(
            UsageRefreshResult.Success(Snapshot(2, 20)),
            UsageRefreshResult.Success(Snapshot(3, 30)));
        var coordinator = Coordinator(source, new FakeStore(cached), new FakeDelay());
        var snapshots = new List<WidgetSnapshot>();
        var states = new List<RefreshState>();
        coordinator.SnapshotChanged += _ => throw new InvalidOperationException("subscriber");
        coordinator.SnapshotChanged += snapshots.Add;
        coordinator.StateChanged += _ => throw new InvalidOperationException("subscriber");
        coordinator.StateChanged += states.Add;

        await coordinator.InitializeAsync(TestContext.Current.CancellationToken);
        await coordinator.RefreshNowAsync(TestContext.Current.CancellationToken);
        await coordinator.RefreshNowAsync(TestContext.Current.CancellationToken);

        Assert.Equal(3, snapshots.Count);
        Assert.Equal(2, source.CallCount);
        Assert.Equal(RefreshState.Fresh, coordinator.State);
        Assert.Contains(RefreshState.Refreshing, states);
        await coordinator.DisposeAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Natural_delay_completion_can_race_with_manual_refresh_or_dispose(
        bool dispose)
    {
        var cancellationEntered = NewSignal();
        var releaseCancellation = NewSignal();
        var callbackCount = 0;
        var source = new FakeSource(
            UsageRefreshResult.Failed(UsageRefreshFailure.Network),
            UsageRefreshResult.Success(Snapshot(2, 20)),
            UsageRefreshResult.Success(Snapshot(3, 30)));
        var delay = new FakeDelay();
        var coordinator = new RefreshCoordinator(
            source,
            new FakeStore(),
            delay,
            pumpExitBarrier: null,
            beforeDelayCancellation: () =>
            {
                if (Interlocked.Increment(ref callbackCount) != 1)
                    return;
                cancellationEntered.TrySetResult();
                releaseCancellation.Task.GetAwaiter().GetResult();
            });
        await coordinator.InitializeAsync(TestContext.Current.CancellationToken);
        coordinator.Start();
        await delay.WaitForCountAsync(1);

        var racingOperation = dispose
            ? Task.Run(
                async () => await coordinator.DisposeAsync(),
                TestContext.Current.CancellationToken)
            : Task.Run(
                () => coordinator.RefreshNowAsync(TestContext.Current.CancellationToken),
                TestContext.Current.CancellationToken);
        await cancellationEntered.Task.WaitAsync(TestContext.Current.CancellationToken);
        delay.Requests[0].Complete();
        _ = await Task.WhenAny(
            delay.WaitForCountAsync(2),
            Task.Delay(100, TestContext.Current.CancellationToken));
        releaseCancellation.TrySetResult();

        await racingOperation;
        if (!dispose)
            await coordinator.DisposeAsync();
    }

    [Theory]
    [InlineData("LoginRequired")]
    [InlineData("AdapterIncompatible")]
    public async Task Periodic_loop_waits_for_manual_pump_started_during_old_pump_exit(
        string failureName)
    {
        var oldPumpExitEntered = NewSignal();
        var releaseOldPumpExit = NewSignal();
        var manualStarted = NewSignal();
        var releaseManual = NewSignal();
        var exitCount = 0;
        var callCount = 0;
        var failure = Enum.Parse<UsageRefreshFailure>(failureName);
        var source = new FakeSource(async cancellationToken =>
        {
            callCount++;
            if (callCount == 1)
                return UsageRefreshResult.Failed(UsageRefreshFailure.Network);
            manualStarted.TrySetResult();
            await releaseManual.Task.WaitAsync(cancellationToken);
            return UsageRefreshResult.Failed(failure);
        });
        var delay = new FakeDelay();
        var coordinator = new RefreshCoordinator(
            source,
            new FakeStore(),
            delay,
            async () =>
            {
                if (Interlocked.Increment(ref exitCount) != 1)
                    return;
                oldPumpExitEntered.TrySetResult();
                await releaseOldPumpExit.Task;
            });
        await coordinator.InitializeAsync(TestContext.Current.CancellationToken);
        coordinator.Start();
        await oldPumpExitEntered.Task.WaitAsync(TestContext.Current.CancellationToken);

        var manual = coordinator.RefreshNowAsync(TestContext.Current.CancellationToken);
        await manualStarted.Task.WaitAsync(TestContext.Current.CancellationToken);
        releaseOldPumpExit.TrySetResult();
        await Task.Delay(150, TestContext.Current.CancellationToken);
        var delaysBeforeManualCompleted = delay.Requests.Select(request => request.Delay).ToArray();
        releaseManual.TrySetResult();
        await manual;
        await delay.WaitForCountAsync(1);
        var firstDelay = delay.Requests[0].Delay;
        var refreshCount = source.CallCount;
        await coordinator.DisposeAsync();

        Assert.Empty(delaysBeforeManualCompleted);
        Assert.Equal(Timeout.InfiniteTimeSpan, firstDelay);
        Assert.Equal(2, refreshCount);
    }

    private static RefreshCoordinator Coordinator(
        IUsageRefreshSource source,
        IWidgetStateStore store,
        IRefreshDelay delay) => new(source, store, delay);

    private static WidgetSnapshot Snapshot(int value, int minute) => WidgetSnapshot.Create(
        "CNY", value, value, value, value, value, value * 2,
        new DateTimeOffset(2026, 7, 17, 12, minute, 0, TimeSpan.FromHours(8)),
        "Asia/Shanghai");

    private static TaskCompletionSource NewSignal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed class FakeSource : IUsageRefreshSource
    {
        private readonly Queue<Func<CancellationToken, Task<UsageRefreshResult>>> _results = [];

        internal FakeSource(params UsageRefreshResult[] results)
        {
            foreach (var result in results)
                _results.Enqueue(_ => Task.FromResult(result));
        }

        internal FakeSource(Func<CancellationToken, Task<UsageRefreshResult>> result)
        {
            _results.Enqueue(result);
            _results.Enqueue(result);
        }

        internal int CallCount { get; private set; }

        public Task<UsageRefreshResult> RefreshAsync(CancellationToken cancellationToken)
        {
            CallCount++;
            if (_results.Count == 0)
                return Task.FromResult(UsageRefreshResult.Failed(UsageRefreshFailure.Network));
            return _results.Dequeue()(cancellationToken);
        }
    }

    private sealed class FakeStore : IWidgetStateStore
    {
        private readonly WidgetSnapshot? _snapshot;

        internal FakeStore(WidgetSnapshot? snapshot = null)
        {
            _snapshot = snapshot;
        }

        internal Exception? SaveException { get; init; }
        internal List<WidgetSnapshot> SavedSnapshots { get; } = [];

        public Task<StoredState> LoadAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new StoredState(_snapshot, AppSettings.Default));

        public Task SaveSnapshotAsync(
            WidgetSnapshot snapshot,
            CancellationToken cancellationToken)
        {
            if (SaveException is not null)
                return Task.FromException(SaveException);
            SavedSnapshots.Add(snapshot);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeDelay : IRefreshDelay
    {
        internal List<DelayRequest> Requests { get; } = [];

        public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
        {
            var request = new DelayRequest(delay, cancellationToken);
            Requests.Add(request);
            return request.Task;
        }

        internal async Task WaitForCountAsync(int count)
        {
            var timeout = DateTime.UtcNow + TimeSpan.FromSeconds(5);
            while (Requests.Count < count && DateTime.UtcNow < timeout)
                await Task.Yield();
            Assert.True(Requests.Count >= count, $"Expected {count} delay requests.");
        }
    }

    private sealed class DelayRequest
    {
        private readonly TaskCompletionSource _completion = NewSignal();
        private readonly CancellationTokenRegistration _registration;

        internal DelayRequest(TimeSpan delay, CancellationToken cancellationToken)
        {
            Delay = delay;
            _registration = cancellationToken.Register(() => _completion.TrySetCanceled(cancellationToken));
        }

        internal TimeSpan Delay { get; }
        internal Task Task => _completion.Task;
        internal bool IsCanceled => Task.IsCanceled;

        internal void Complete()
        {
            _registration.Dispose();
            _completion.TrySetResult();
        }
    }
}
