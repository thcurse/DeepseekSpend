using DeepSeekSpendWidget.Services;

namespace DeepSeekSpendWidget.Tests;

public sealed class DesktopWindowPlacementServiceTests
{
    [Fact]
    public void Topmost_detaches_window_and_enables_topmost()
    {
        var host = new FakeDesktopWindowHost();
        var api = new FakeDesktopWindowApi { WorkerWindow = new IntPtr(42) };
        using var service = new DesktopWindowPlacementService(host, api);

        service.Apply(isTopmost: true);

        Assert.Equal([IntPtr.Zero], api.Parents);
        Assert.True(host.Topmost);
    }

    [Fact]
    public void Desktop_mode_parents_to_WorkerW_and_disables_topmost()
    {
        var host = new FakeDesktopWindowHost { Topmost = true };
        var worker = new IntPtr(42);
        var api = new FakeDesktopWindowApi { WorkerWindow = worker };
        using var service = new DesktopWindowPlacementService(host, api);

        service.Apply(isTopmost: false);

        Assert.Equal([worker], api.Parents);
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
        Assert.Equal([IntPtr.Zero], api.Parents);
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

        Assert.Equal([worker], api.Parents);
        Assert.Equal(1, host.TopmostSetCount);
    }

    [Fact]
    public void Switching_modes_and_dispose_restore_normal_window_once()
    {
        var host = new FakeDesktopWindowHost();
        var worker = new IntPtr(42);
        var api = new FakeDesktopWindowApi { WorkerWindow = worker };
        var service = new DesktopWindowPlacementService(host, api);

        service.Apply(isTopmost: false);
        service.Apply(isTopmost: true);
        service.Dispose();
        service.Dispose();

        Assert.Equal([worker, IntPtr.Zero], api.Parents);
        Assert.False(host.Topmost);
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

        internal List<IntPtr> Parents { get; } = [];

        internal int FindExistingWorkerWindowCount { get; private set; }

        public IntPtr FindExistingWorkerWindow()
        {
            FindExistingWorkerWindowCount++;
            return WorkerWindow;
        }

        public void SetParent(IntPtr childWindow, IntPtr parentWindow)
        {
            Assert.Equal(new IntPtr(7), childWindow);
            Parents.Add(parentWindow);
        }
    }
}
