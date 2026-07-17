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
    IntPtr FindWorkerWindow();

    void SetParent(IntPtr childWindow, IntPtr parentWindow);
}

internal sealed class DesktopWindowPlacementService : IDisposable
{
    private readonly IDesktopWindowHost _host;
    private readonly IDesktopWindowApi _api;
    private bool _hasApplied;
    private bool _isTopmost;
    private IntPtr _parent;
    private bool _disposed;

    internal DesktopWindowPlacementService(Window window)
        : this(new WpfDesktopWindowHost(window), new DesktopWindowApi())
    {
    }

    internal DesktopWindowPlacementService(
        IDesktopWindowHost host,
        IDesktopWindowApi api)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _api = api ?? throw new ArgumentNullException(nameof(api));
    }

    internal void Apply(bool isTopmost)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var desiredParent = isTopmost ? IntPtr.Zero : _api.FindWorkerWindow();
        if (!_hasApplied || _parent != desiredParent)
            _api.SetParent(_host.Handle, desiredParent);
        if (!_hasApplied || _isTopmost != isTopmost)
            _host.Topmost = isTopmost;

        _parent = desiredParent;
        _isTopmost = isTopmost;
        _hasApplied = true;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        if (_hasApplied && _parent != IntPtr.Zero)
            _api.SetParent(_host.Handle, IntPtr.Zero);
        if (_hasApplied && _isTopmost)
            _host.Topmost = false;

        _parent = IntPtr.Zero;
        _isTopmost = false;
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
        private const uint SpawnWorkerMessage = 0x052C;

        public IntPtr FindWorkerWindow()
        {
            var progman = NativeMethods.FindWindow("Progman", null);
            if (progman != IntPtr.Zero)
            {
                _ = NativeMethods.SendMessageTimeout(
                    progman,
                    SpawnWorkerMessage,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    SendMessageTimeoutFlags.Normal,
                    1000,
                    out _);
            }

            var worker = IntPtr.Zero;
            _ = NativeMethods.EnumWindows((topLevelWindow, _) =>
            {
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

            return worker;
        }

        public void SetParent(IntPtr childWindow, IntPtr parentWindow)
        {
            _ = NativeMethods.SetParent(childWindow, parentWindow);
        }

        private static bool IsWorkerWindow(IntPtr window)
        {
            var className = new StringBuilder(64);
            return NativeMethods.GetClassName(window, className, className.Capacity) > 0
                && string.Equals(className.ToString(), "WorkerW", StringComparison.Ordinal);
        }
    }

    [Flags]
    private enum SendMessageTimeoutFlags : uint
    {
        Normal = 0,
    }

    private static class NativeMethods
    {
        internal delegate bool EnumWindowsProc(IntPtr window, IntPtr parameter);

        [DllImport("user32.dll", EntryPoint = "FindWindowW", CharSet = CharSet.Unicode)]
        internal static extern IntPtr FindWindow(string className, string? windowName);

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

        [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", SetLastError = true)]
        internal static extern IntPtr SendMessageTimeout(
            IntPtr window,
            uint message,
            IntPtr wParam,
            IntPtr lParam,
            SendMessageTimeoutFlags flags,
            uint timeout,
            out IntPtr result);

        [DllImport("user32.dll", EntryPoint = "GetClassNameW", CharSet = CharSet.Unicode)]
        internal static extern int GetClassName(
            IntPtr window,
            StringBuilder className,
            int maximumCount);
    }
}
