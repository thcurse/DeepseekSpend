using Microsoft.Win32;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;

namespace DeepSeekSpendWidget.Services;

internal interface IDesktopWindowHost
{
    IntPtr Handle { get; }

    bool Topmost { get; set; }
}

internal interface IDesktopWindowApi
{
    IntPtr FindExistingWorkerWindow();

    bool IsWindow(IntPtr window);

    bool TrySetParent(IntPtr childWindow, IntPtr parentWindow);
}

internal interface IDesktopPlacementEventSource : IDisposable
{
    event EventHandler? Invalidated;
}

internal sealed class DesktopWindowPlacementService : IDisposable
{
    private readonly IDesktopWindowHost _host;
    private readonly IDesktopWindowApi _api;
    private readonly IDesktopPlacementEventSource _eventSource;
    private bool _hasApplied;
    private bool _hasKnownParent;
    private bool _isTopmost;
    private IntPtr _parent;
    private volatile bool _parentInvalidated;
    private bool _disposed;

    internal DesktopWindowPlacementService(Window window)
        : this(
            new WpfDesktopWindowHost(window),
            new DesktopWindowApi(),
            new DesktopPlacementEventSource(window))
    {
    }

    internal DesktopWindowPlacementService(
        IDesktopWindowHost host,
        IDesktopWindowApi api,
        IDesktopPlacementEventSource? eventSource = null)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _api = api ?? throw new ArgumentNullException(nameof(api));
        _eventSource = eventSource ?? new NullDesktopPlacementEventSource();
        _eventSource.Invalidated += OnPlacementInvalidated;
    }

    internal event EventHandler? PlacementInvalidated;

    internal void Apply(bool isTopmost)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_hasApplied && _isTopmost != isTopmost)
        {
            throw new InvalidOperationException(
                "Changing desktop placement mode requires a new window.");
        }

        if (_parentInvalidated)
        {
            _hasKnownParent = false;
            _parentInvalidated = false;
        }

        var childWindow = _host.Handle;
        var childIsValid = childWindow != IntPtr.Zero && _api.IsWindow(childWindow);
        if (!isTopmost && !childIsValid)
        {
            _hasKnownParent = false;
        }
        else if (!isTopmost)
        {
            ApplyDesktopParent(childWindow);
        }

        if (!_hasApplied || _isTopmost != isTopmost)
            _host.Topmost = isTopmost;

        _isTopmost = isTopmost;
        _hasApplied = true;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        _eventSource.Invalidated -= OnPlacementInvalidated;
        _eventSource.Dispose();
        PlacementInvalidated = null;

        var childWindow = _host.Handle;
        if (_hasKnownParent
            && _parent != IntPtr.Zero
            && childWindow != IntPtr.Zero
            && _api.IsWindow(childWindow))
        {
            _ = _api.TrySetParent(childWindow, IntPtr.Zero);
        }
        if (_hasApplied && _isTopmost)
            _host.Topmost = false;

        _hasKnownParent = false;
        _parent = IntPtr.Zero;
        _isTopmost = false;
    }

    private void ApplyDesktopParent(IntPtr childWindow)
    {
        var workerWindow = _api.FindExistingWorkerWindow();
        if (workerWindow == IntPtr.Zero || !_api.IsWindow(workerWindow))
        {
            EnsureNormalParent(childWindow, force: false);
            return;
        }

        if (_hasKnownParent && _parent == workerWindow)
            return;

        if (!TryCacheParent(childWindow, workerWindow))
            EnsureNormalParent(childWindow, force: true);
    }

    private void EnsureNormalParent(IntPtr childWindow, bool force)
    {
        if (!force && _hasKnownParent && _parent == IntPtr.Zero)
            return;

        TryCacheParent(childWindow, IntPtr.Zero);
    }

    private bool TryCacheParent(IntPtr childWindow, IntPtr parentWindow)
    {
        if (!_api.TrySetParent(childWindow, parentWindow))
        {
            _hasKnownParent = false;
            return false;
        }

        _parent = parentWindow;
        _hasKnownParent = true;
        return true;
    }

    private void OnPlacementInvalidated(object? sender, EventArgs e)
    {
        if (_disposed)
            return;

        _parentInvalidated = true;
        var handlers = PlacementInvalidated;
        if (handlers is null)
            return;

        foreach (EventHandler handler in handlers.GetInvocationList())
        {
            try
            {
                handler(this, EventArgs.Empty);
            }
            catch
            {
            }
        }
    }

    private sealed class WpfDesktopWindowHost : IDesktopWindowHost
    {
        private readonly Window _window;

        internal WpfDesktopWindowHost(Window window)
        {
            _window = window ?? throw new ArgumentNullException(nameof(window));
        }

        public IntPtr Handle => new WindowInteropHelper(_window).Handle;

        public bool Topmost
        {
            get => _window.Topmost;
            set => _window.Topmost = value;
        }
    }

    private sealed class DesktopWindowApi : IDesktopWindowApi
    {
        public IntPtr FindExistingWorkerWindow()
        {
            var worker = IntPtr.Zero;
            var existingWorker = IntPtr.Zero;
            _ = NativeMethods.EnumWindows((topLevelWindow, _) =>
            {
                if (existingWorker == IntPtr.Zero && IsWorkerWindow(topLevelWindow))
                    existingWorker = topLevelWindow;

                var shellView = NativeMethods.FindWindowEx(
                    topLevelWindow,
                    IntPtr.Zero,
                    "SHELLDLL_DefView",
                    null);
                if (shellView == IntPtr.Zero)
                    return true;

                worker = NativeMethods.FindWindowEx(
                    IntPtr.Zero,
                    topLevelWindow,
                    "WorkerW",
                    null);
                if (worker == IntPtr.Zero && IsWorkerWindow(topLevelWindow))
                    worker = topLevelWindow;
                return worker == IntPtr.Zero;
            }, IntPtr.Zero);

            return worker != IntPtr.Zero ? worker : existingWorker;
        }

        public bool IsWindow(IntPtr window) => NativeMethods.IsWindow(window);

        public bool TrySetParent(IntPtr childWindow, IntPtr parentWindow)
        {
            Marshal.SetLastPInvokeError(0);
            var previousParent = NativeMethods.SetParent(childWindow, parentWindow);
            var error = Marshal.GetLastPInvokeError();
            return previousParent != IntPtr.Zero || error == 0;
        }

        private static bool IsWorkerWindow(IntPtr window)
        {
            var className = new StringBuilder(64);
            return NativeMethods.GetClassName(window, className, className.Capacity) > 0
                && string.Equals(className.ToString(), "WorkerW", StringComparison.Ordinal);
        }
    }

    private sealed class DesktopPlacementEventSource : IDesktopPlacementEventSource
    {
        private readonly HwndSource? _source;
        private readonly HwndSourceHook _hook;
        private readonly int _taskbarCreatedMessage;
        private bool _disposed;

        internal DesktopPlacementEventSource(Window window)
        {
            ArgumentNullException.ThrowIfNull(window);
            var handle = new WindowInteropHelper(window).Handle;
            _source = handle == IntPtr.Zero ? null : HwndSource.FromHwnd(handle);
            _hook = OnWindowMessage;
            _taskbarCreatedMessage = unchecked((int)NativeMethods.RegisterWindowMessage(
                "TaskbarCreated"));
            _source?.AddHook(_hook);
            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        }

        public event EventHandler? Invalidated;

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;

            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            _source?.RemoveHook(_hook);
            Invalidated = null;
        }

        private IntPtr OnWindowMessage(
            IntPtr window,
            int message,
            IntPtr wParam,
            IntPtr lParam,
            ref bool handled)
        {
            if (!_disposed
                && _taskbarCreatedMessage != 0
                && message == _taskbarCreatedMessage)
            {
                Invalidated?.Invoke(this, EventArgs.Empty);
            }

            return IntPtr.Zero;
        }

        private void OnDisplaySettingsChanged(object? sender, EventArgs e)
        {
            if (!_disposed)
                Invalidated?.Invoke(this, EventArgs.Empty);
        }
    }

    private sealed class NullDesktopPlacementEventSource : IDesktopPlacementEventSource
    {
        public event EventHandler? Invalidated
        {
            add { }
            remove { }
        }

        public void Dispose()
        {
        }
    }

    private static class NativeMethods
    {
        internal delegate bool EnumWindowsProc(IntPtr window, IntPtr parameter);

        [DllImport("user32.dll", EntryPoint = "FindWindowExW", CharSet = CharSet.Unicode)]
        internal static extern IntPtr FindWindowEx(
            IntPtr parent,
            IntPtr childAfter,
            string className,
            string? windowName);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool EnumWindows(
            EnumWindowsProc callback,
            IntPtr parameter);

        [DllImport("user32.dll", EntryPoint = "SetParent", SetLastError = true)]
        internal static extern IntPtr SetParent(IntPtr child, IntPtr newParent);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool IsWindow(IntPtr window);

        [DllImport("user32.dll", EntryPoint = "RegisterWindowMessageW", CharSet = CharSet.Unicode)]
        internal static extern uint RegisterWindowMessage(string message);

        [DllImport("user32.dll", EntryPoint = "GetClassNameW", CharSet = CharSet.Unicode)]
        internal static extern int GetClassName(
            IntPtr window,
            StringBuilder className,
            int maximumCount);
    }
}
