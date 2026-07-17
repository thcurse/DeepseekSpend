using System.IO;
using System.Windows.Threading;
using DeepSeekSpendWidget.Probe.Probe;
using Microsoft.Web.WebView2.Core;

namespace DeepSeekSpendWidget.Services;

internal sealed class DeepSeekSessionService : IAsyncDisposable
{
    private static readonly TimeSpan DefaultRefreshTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan WebViewReleaseDelay = TimeSpan.FromMilliseconds(200);

    private readonly Dispatcher _dispatcher;
    private readonly string _profilePath;
    private readonly TimeSpan _refreshTimeout;
    private readonly SemaphoreSlim _operationGate = new(1, 1);
    private readonly object _captureSync = new();

    private LoginWindow? _window;
    private WebView2NetworkObserver? _observer;
    private RefreshCapture? _activeCapture;
    private long _refreshGeneration;
    private bool _disposed;

    internal DeepSeekSessionService(
        string? profilePath = null,
        TimeSpan? refreshTimeout = null,
        Dispatcher? dispatcher = null)
    {
        _dispatcher = dispatcher
            ?? System.Windows.Application.Current?.Dispatcher
            ?? Dispatcher.CurrentDispatcher;
        _profilePath = Path.GetFullPath(profilePath ?? GetDefaultProfilePath());
        _refreshTimeout = refreshTimeout ?? DefaultRefreshTimeout;

        if (_refreshTimeout <= TimeSpan.Zero || _refreshTimeout > DefaultRefreshTimeout)
            throw new ArgumentOutOfRangeException(nameof(refreshTimeout));
    }

    internal static string GetDefaultProfilePath()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
            throw new InvalidOperationException("Local application data is unavailable.");

        return Path.Combine(localAppData, "DeepSeekSpendWidget", "WebView2");
    }

    internal async Task ShowLoginAsync()
    {
        ThrowIfDisposed();
        await _operationGate.WaitAsync();
        try
        {
            ThrowIfDisposed();
            await EnsureInitializedAsync();
            await InvokeOnDispatcherAsync(() => _window!.ShowForLogin());
        }
        finally
        {
            _operationGate.Release();
        }
    }

    internal async Task<UsageRefreshResult> RefreshAsync(CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        await _operationGate.WaitAsync(cancellationToken);
        try
        {
            ThrowIfDisposed();
            try
            {
                await EnsureInitializedAsync();
                return await RefreshCoreAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                return UsageRefreshResult.Failed(UsageRefreshFailure.Network);
            }
        }
        finally
        {
            _operationGate.Release();
        }
    }

    internal async Task ClearLoginStateAsync()
    {
        ThrowIfDisposed();
        await _operationGate.WaitAsync();
        try
        {
            ThrowIfDisposed();
            await TearDownWebViewAsync();
            await Task.Delay(WebViewReleaseDelay);

            if (Directory.Exists(_profilePath) && IsProductionProfilePath(_profilePath))
                Directory.Delete(_profilePath, recursive: true);
        }
        finally
        {
            _operationGate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _operationGate.WaitAsync();
        try
        {
            if (_disposed)
                return;

            _disposed = true;
            await TearDownWebViewAsync();
        }
        finally
        {
            _operationGate.Release();
        }
    }

    private async Task EnsureInitializedAsync()
    {
        if (_window is not null)
            return;

        await InvokeOnDispatcherAsync(async () =>
        {
            if (_window is not null)
                return;

            var window = new LoginWindow();
            try
            {
                await window.InitializeAsync(_profilePath);
                window.ShowActivated = false;
                window.ShowInTaskbar = false;
                window.Opacity = 0;
                window.Left = -32000;
                window.Top = -32000;
                window.Show();
                window.Hide();
                window.Opacity = 1;
                window.ShowInTaskbar = true;
                window.ShowActivated = true;
                _window = window;
                _observer = new WebView2NetworkObserver(window.CoreWebView2);
            }
            catch
            {
                window.CloseForShutdown();
                throw;
            }
        });
    }

    private async Task<UsageRefreshResult> RefreshCoreAsync(
        CancellationToken cancellationToken)
    {
        var capture = new RefreshCapture(Interlocked.Increment(ref _refreshGeneration));
        EventHandler<ResponseCandidate> candidateHandler =
            (_, candidate) => OnCandidateCaptured(capture, candidate);
        var navigationGate = new RefreshNavigationGate();
        EventHandler<CoreWebView2NavigationStartingEventArgs> navigationStartingHandler =
            (_, args) => navigationGate.ObserveStarting(args.NavigationId);
        EventHandler<CoreWebView2NavigationCompletedEventArgs> navigationHandler =
            (_, args) =>
            {
                if (navigationGate.IsCurrentFailure(args.NavigationId, args.IsSuccess))
                    capture.NetworkFailed.TrySetResult(true);
            };
        EventHandler<CoreWebView2ProcessFailedEventArgs> processFailedHandler =
            (_, _) => capture.NetworkFailed.TrySetResult(true);
        EventHandler<CoreWebView2WebResourceResponseReceivedEventArgs> responseHandler =
            (_, args) => OnWebResourceResponseReceived(capture, args);

        Uri? initialUri = null;
        lock (_captureSync)
        {
            _activeCapture = capture;
        }

        try
        {
            await InvokeOnDispatcherAsync(() =>
            {
                initialUri = _window!.CurrentUri;
                _observer!.CandidateCaptured += candidateHandler;
                _window.CoreWebView2.NavigationStarting += navigationStartingHandler;
                _window.CoreWebView2.NavigationCompleted += navigationHandler;
                _window.CoreWebView2.ProcessFailed += processFailedHandler;
                _window.CoreWebView2.WebResourceResponseReceived += responseHandler;
                _observer.Start();
                _window.NavigateToUsageOrReload();
            });

            var timeoutTask = Task.Delay(_refreshTimeout, cancellationToken);
            var completed = await Task.WhenAny(
                capture.Completion.Task,
                capture.LoginRequired.Task,
                capture.NetworkFailed.Task,
                timeoutTask);

            if (capture.LoginRequired.Task.IsCompletedSuccessfully)
                return UsageRefreshResult.Failed(UsageRefreshFailure.LoginRequired);

            if (completed == capture.Completion.Task)
                return await capture.Completion.Task;

            if (completed == capture.NetworkFailed.Task)
                return UsageRefreshResult.Failed(UsageRefreshFailure.Network);

            await timeoutTask;
            var finalResult = TryBuildCompleteResult(capture);
            if (finalResult is not null)
                return finalResult;

            var finalUri = await InvokeOnDispatcherAsync(() => _window!.CurrentUri);
            return IsLoginPage(initialUri) || IsLoginPage(finalUri)
                ? UsageRefreshResult.Failed(UsageRefreshFailure.LoginRequired)
                : UsageRefreshResult.Failed(UsageRefreshFailure.Timeout);
        }
        finally
        {
            lock (_captureSync)
            {
                capture.Accepting = false;
                if (ReferenceEquals(_activeCapture, capture))
                    _activeCapture = null;
                capture.Candidates.Clear();
            }

            await InvokeOnDispatcherAsync(() =>
            {
                _observer?.Stop();
                if (_observer is not null)
                    _observer.CandidateCaptured -= candidateHandler;
                if (_window is not null)
                {
                    _window.CoreWebView2.NavigationStarting -= navigationStartingHandler;
                    _window.CoreWebView2.NavigationCompleted -= navigationHandler;
                    _window.CoreWebView2.ProcessFailed -= processFailedHandler;
                    _window.CoreWebView2.WebResourceResponseReceived -= responseHandler;
                }
            });
        }
    }

    private void OnWebResourceResponseReceived(
        RefreshCapture capture,
        CoreWebView2WebResourceResponseReceivedEventArgs args)
    {
        if (!Uri.TryCreate(args.Request.Uri, UriKind.Absolute, out var uri)
            || !ProductionResponsePolicy.IsLoginRequired(
                uri,
                args.Response.StatusCode))
        {
            return;
        }

        lock (_captureSync)
        {
            if (capture.Accepting
                && ReferenceEquals(_activeCapture, capture)
                && _activeCapture.Generation == capture.Generation)
            {
                capture.LoginRequired.TrySetResult(true);
            }
        }
    }

    private void OnCandidateCaptured(
        RefreshCapture capture,
        ResponseCandidate candidate)
    {
        lock (_captureSync)
        {
            if (!capture.Accepting
                || !ReferenceEquals(_activeCapture, capture)
                || _activeCapture.Generation != capture.Generation)
            {
                return;
            }

            capture.Candidates.Add(candidate);
            try
            {
                var observedAt = DateTimeOffset.UtcNow;
                var source = DeepSeekUsageSnapshotAdapter.Build(capture.Candidates, observedAt);
                if (source.IsComplete)
                    capture.Completion.TrySetResult(
                        UsageSnapshotConverter.Convert(source, observedAt));
            }
            catch (ArgumentException)
            {
                capture.Completion.TrySetResult(UsageRefreshResult.Failed(
                    UsageRefreshFailure.AdapterIncompatible));
            }
            catch (OverflowException)
            {
                capture.Completion.TrySetResult(UsageRefreshResult.Failed(
                    UsageRefreshFailure.AdapterIncompatible));
            }
        }
    }

    private UsageRefreshResult? TryBuildCompleteResult(RefreshCapture capture)
    {
        lock (_captureSync)
        {
            try
            {
                var observedAt = DateTimeOffset.UtcNow;
                var source = DeepSeekUsageSnapshotAdapter.Build(capture.Candidates, observedAt);
                return source.IsComplete
                    ? UsageSnapshotConverter.Convert(source, observedAt)
                    : null;
            }
            catch (ArgumentException)
            {
                return UsageRefreshResult.Failed(UsageRefreshFailure.AdapterIncompatible);
            }
            catch (OverflowException)
            {
                return UsageRefreshResult.Failed(UsageRefreshFailure.AdapterIncompatible);
            }
        }
    }

    private async Task TearDownWebViewAsync()
    {
        var observer = _observer;
        var window = _window;
        _observer = null;
        _window = null;

        if (observer is null && window is null)
            return;

        await InvokeOnDispatcherAsync(() =>
        {
            observer?.Stop();
            observer?.Dispose();
            window?.CloseForShutdown();
        });
    }

    private static bool IsLoginPage(Uri? uri)
    {
        if (uri is null || !ProductionNavigationPolicy.IsAllowed(uri))
            return false;

        var path = uri.AbsolutePath.Trim('/').ToLowerInvariant();
        return path.Contains("sign_in", StringComparison.Ordinal)
            || path.Contains("sign-in", StringComparison.Ordinal)
            || path.Contains("signin", StringComparison.Ordinal)
            || path.Contains("login", StringComparison.Ordinal)
            || path.Equals("auth", StringComparison.Ordinal)
            || path.StartsWith("auth/", StringComparison.Ordinal);
    }

    private static bool IsProductionProfilePath(string profilePath)
    {
        var productionRoot = TrimEndingSeparators(Path.GetFullPath(GetDefaultProfilePath()));
        var candidate = TrimEndingSeparators(Path.GetFullPath(profilePath));
        var relative = Path.GetRelativePath(productionRoot, candidate);

        return relative == "."
            || (!Path.IsPathRooted(relative)
                && !relative.Equals("..", StringComparison.Ordinal)
                && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                && !relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal));
    }

    private static string TrimEndingSeparators(string path) =>
        path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private Task InvokeOnDispatcherAsync(Action action)
    {
        if (_dispatcher.CheckAccess())
        {
            action();
            return Task.CompletedTask;
        }

        return _dispatcher.InvokeAsync(action).Task;
    }

    private Task InvokeOnDispatcherAsync(Func<Task> action)
    {
        if (_dispatcher.CheckAccess())
            return action();

        return _dispatcher.InvokeAsync(action).Task.Unwrap();
    }

    private async Task<T> InvokeOnDispatcherAsync<T>(Func<T> action)
    {
        if (_dispatcher.CheckAccess())
            return action();

        return await _dispatcher.InvokeAsync(action).Task;
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    private sealed class RefreshCapture(long generation)
    {
        internal long Generation { get; } = generation;

        internal List<ResponseCandidate> Candidates { get; } = [];

        internal TaskCompletionSource<UsageRefreshResult> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal TaskCompletionSource<bool> NetworkFailed { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal TaskCompletionSource<bool> LoginRequired { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal bool Accepting { get; set; } = true;
    }
}

internal sealed class RefreshNavigationGate
{
    private readonly object _sync = new();
    private ulong? _navigationId;

    internal void ObserveStarting(ulong navigationId)
    {
        lock (_sync)
        {
            _navigationId = navigationId;
        }
    }

    internal bool IsCurrentFailure(ulong navigationId, bool isSuccess)
    {
        lock (_sync)
        {
            return !isSuccess && _navigationId == navigationId;
        }
    }
}

internal static class ProductionResponsePolicy
{
    internal static bool IsLoginRequired(Uri uri, int statusCode)
    {
        ArgumentNullException.ThrowIfNull(uri);
        return statusCode is 401 or 403
            && ProductionNavigationPolicy.IsAllowed(uri);
    }
}
