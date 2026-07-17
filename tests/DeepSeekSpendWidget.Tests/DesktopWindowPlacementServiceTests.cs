using DeepSeekSpendWidget.Services;

namespace DeepSeekSpendWidget.Tests;

public sealed class DesktopWindowPlacementServiceTests
{
    [Fact]
    public void Initial_topmost_does_not_reparent_and_enables_topmost()
    {
        var host = new FakeDesktopWindowHost();
        var api = new FakeDesktopWindowApi { WorkerWindow = new IntPtr(42) };
        using var service = new DesktopWindowPlacementService(host, api);

        service.Apply(isTopmost: true);

        Assert.Empty(api.ParentAttempts);
        Assert.True(host.Topmost);
    }

    [Fact]
    public void Switching_modes_is_rejected_before_reparenting_the_same_window()
    {
        var host = new FakeDesktopWindowHost();
        var worker = new IntPtr(42);
        var api = new FakeDesktopWindowApi { WorkerWindow = worker };
        using var service = new DesktopWindowPlacementService(host, api);

        service.Apply(isTopmost: false);

        var exception = Assert.Throws<InvalidOperationException>(
            () => service.Apply(isTopmost: true));

        Assert.Contains("new window", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal([worker], api.ParentAttempts);
        Assert.False(host.Topmost);
    }

    [Fact]
    public void Desktop_mode_parents_to_WorkerW_and_disables_topmost()
    {
        var host = new FakeDesktopWindowHost { Topmost = true };
        var worker = new IntPtr(42);
        var api = new FakeDesktopWindowApi { WorkerWindow = worker };
        using var service = new DesktopWindowPlacementService(host, api);

        service.Apply(isTopmost: false);

        Assert.Equal([worker], api.ParentAttempts);
        Assert.False(host.Topmost);
    }

    [Fact]
    public void Missing_WorkerW_falls_back_to_normal_non_topmost_window()
    {
        var host = new FakeDesktopWindowHost { Topmost = true };
        var api = new FakeDesktopWindowApi();
        using var service = new DesktopWindowPlacementService(host, api);

        var exception = Record.Exception(() => service.Apply(isTopmost: false));

        Assert.Null(exception);
        Assert.Equal(1, api.FindExistingWorkerWindowCount);
        Assert.Equal([IntPtr.Zero], api.ParentAttempts);
        Assert.False(host.Topmost);
    }

    [Fact]
    public void Invalid_WorkerW_is_not_used_and_falls_back_to_normal_window()
    {
        var host = new FakeDesktopWindowHost { Topmost = true };
        var worker = new IntPtr(42);
        var api = new FakeDesktopWindowApi { WorkerWindow = worker };
        api.InvalidWindows.Add(worker);
        using var service = new DesktopWindowPlacementService(host, api);

        service.Apply(isTopmost: false);

        Assert.Contains(worker, api.WindowValidityChecks);
        Assert.Equal([IntPtr.Zero], api.ParentAttempts);
        Assert.False(host.Topmost);
    }

    [Fact]
    public void Failed_attach_explicitly_detaches_to_normal_window()
    {
        var host = new FakeDesktopWindowHost { Topmost = true };
        var worker = new IntPtr(42);
        var api = new FakeDesktopWindowApi { WorkerWindow = worker };
        api.ParentResults.Enqueue(false);
        api.ParentResults.Enqueue(true);
        using var service = new DesktopWindowPlacementService(host, api);

        service.Apply(isTopmost: false);

        Assert.Equal([worker, IntPtr.Zero], api.ParentAttempts);
        Assert.False(host.Topmost);
    }

    [Fact]
    public void Failed_fallback_is_not_cached_and_is_retried()
    {
        var host = new FakeDesktopWindowHost();
        var worker = new IntPtr(42);
        var api = new FakeDesktopWindowApi { WorkerWindow = worker };
        api.ParentResults.Enqueue(false);
        api.ParentResults.Enqueue(false);
        api.ParentResults.Enqueue(false);
        api.ParentResults.Enqueue(true);
        using var service = new DesktopWindowPlacementService(host, api);

        service.Apply(isTopmost: false);
        service.Apply(isTopmost: false);

        Assert.Equal(
            [worker, IntPtr.Zero, worker, IntPtr.Zero],
            api.ParentAttempts);
    }

    [Fact]
    public void Invalid_widget_handle_never_calls_SetParent()
    {
        var host = new FakeDesktopWindowHost();
        var api = new FakeDesktopWindowApi { WorkerWindow = new IntPtr(42) };
        api.InvalidWindows.Add(host.Handle);
        using var service = new DesktopWindowPlacementService(host, api);

        service.Apply(isTopmost: false);

        Assert.Empty(api.ParentAttempts);
        Assert.False(host.Topmost);
    }

    [Fact]
    public void Repeating_same_mode_is_idempotent()
    {
        var host = new FakeDesktopWindowHost();
        var worker = new IntPtr(42);
        var api = new FakeDesktopWindowApi { WorkerWindow = worker };
        using var service = new DesktopWindowPlacementService(host, api);

        service.Apply(isTopmost: false);
        service.Apply(isTopmost: false);

        Assert.Equal([worker], api.ParentAttempts);
        Assert.Equal(1, host.TopmostSetCount);
    }

    [Fact]
    public void Desktop_dispose_detaches_the_window_once()
    {
        var host = new FakeDesktopWindowHost();
        var worker = new IntPtr(42);
        var api = new FakeDesktopWindowApi { WorkerWindow = worker };
        var service = new DesktopWindowPlacementService(host, api);

        service.Apply(isTopmost: false);
        service.Dispose();
        service.Dispose();

        Assert.Equal([worker, IntPtr.Zero], api.ParentAttempts);
        Assert.False(host.Topmost);
    }

    [Fact]
    public void Topmost_dispose_clears_topmost_without_reparenting()
    {
        var host = new FakeDesktopWindowHost();
        var api = new FakeDesktopWindowApi();
        var service = new DesktopWindowPlacementService(host, api);

        service.Apply(isTopmost: true);
        service.Dispose();
        service.Dispose();

        Assert.Empty(api.ParentAttempts);
        Assert.False(host.Topmost);
    }

    [Fact]
    public void Placement_invalidation_is_forwarded_until_service_is_disposed()
    {
        var host = new FakeDesktopWindowHost();
        var api = new FakeDesktopWindowApi();
        var eventSource = new FakeDesktopPlacementEventSource();
        var service = new DesktopWindowPlacementService(host, api, eventSource);
        var invalidationCount = 0;
        service.PlacementInvalidated += (_, _) => invalidationCount++;

        eventSource.RaiseInvalidated();
        service.Dispose();
        eventSource.RaiseInvalidated();

        Assert.Equal(1, invalidationCount);
        Assert.Equal(0, eventSource.SubscriberCount);
        Assert.True(eventSource.IsDisposed);
    }

    [Fact]
    public void Placement_invalidation_discards_cached_parent_before_next_apply()
    {
        var host = new FakeDesktopWindowHost();
        var worker = new IntPtr(42);
        var api = new FakeDesktopWindowApi { WorkerWindow = worker };
        var eventSource = new FakeDesktopPlacementEventSource();
        using var service = new DesktopWindowPlacementService(host, api, eventSource);

        service.Apply(isTopmost: false);
        eventSource.RaiseInvalidated();
        service.Apply(isTopmost: false);

        Assert.Equal([worker, worker], api.ParentAttempts);
    }

    private sealed class FakeDesktopWindowHost : IDesktopWindowHost
    {
        private bool _topmost;

        public IntPtr Handle { get; } = new(7);

        public bool Topmost
        {
            get => _topmost;
            set
            {
                _topmost = value;
                TopmostSetCount++;
            }
        }

        internal int TopmostSetCount { get; private set; }
    }

    private sealed class FakeDesktopWindowApi : IDesktopWindowApi
    {
        internal IntPtr WorkerWindow { get; set; }

        internal List<IntPtr> ParentAttempts { get; } = [];

        internal List<IntPtr> WindowValidityChecks { get; } = [];

        internal HashSet<IntPtr> InvalidWindows { get; } = [];

        internal Queue<bool> ParentResults { get; } = [];

        internal int FindExistingWorkerWindowCount { get; private set; }

        public IntPtr FindExistingWorkerWindow()
        {
            FindExistingWorkerWindowCount++;
            return WorkerWindow;
        }

        public bool IsWindow(IntPtr window)
        {
            WindowValidityChecks.Add(window);
            return window != IntPtr.Zero && !InvalidWindows.Contains(window);
        }

        public bool TrySetParent(IntPtr childWindow, IntPtr parentWindow)
        {
            Assert.Equal(new IntPtr(7), childWindow);
            ParentAttempts.Add(parentWindow);
            return ParentResults.TryDequeue(out var result) ? result : true;
        }
    }

    private sealed class FakeDesktopPlacementEventSource : IDesktopPlacementEventSource
    {
        private EventHandler? _invalidated;

        public event EventHandler? Invalidated
        {
            add => _invalidated += value;
            remove => _invalidated -= value;
        }

        internal int SubscriberCount => _invalidated?.GetInvocationList().Length ?? 0;

        internal bool IsDisposed { get; private set; }

        internal void RaiseInvalidated() => _invalidated?.Invoke(this, EventArgs.Empty);

        public void Dispose()
        {
            IsDisposed = true;
            _invalidated = null;
        }
    }
}
