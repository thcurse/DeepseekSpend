using System.IO;
using System.Windows.Threading;
using DeepSeekSpendWidget.Probe.Probe;
using Microsoft.Web.WebView2.Core;

namespace DeepSeekSpendWidget.Services;

internal sealed class DeepSeekSessionService : IUsageRefreshSource, IAsyncDisposable
{
    private static readonly TimeSpan DefaultRefreshTimeout = TimeSpan.FromSeconds(10);

    private readonly Dispatcher _dispatcher;
    private readonly string _profilePath;
    private readonly TimeSpan _refreshTimeout;
    private readonly ProfileDirectoryDeleter _profileDirectoryDeleter;
    private readonly ProductionProfileDeletionValidator _profileDeletionValidator;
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
        Dispatcher? dispatcher = null,
        ProfileDirectoryDeleter? profileDirectoryDeleter = null)
    {
        var localAppData = GetLocalAppDataPath();
        var productionRoot = Path.Combine(
            localAppData,
            "DeepSeekSpendWidget",
            "WebView2");
        _dispatcher = dispatcher
            ?? System.Windows.Application.Current?.Dispatcher
            ?? Dispatcher.CurrentDispatcher;
        _profilePath = Path.GetFullPath(profilePath ?? productionRoot);
        _refreshTimeout = refreshTimeout ?? DefaultRefreshTimeout;
        _profileDirectoryDeleter = profileDirectoryDeleter
            ?? ProfileDirectoryDeleter.CreateDefault();
        _profileDeletionValidator = ProductionProfileDeletionValidator.CreateDefault(
            localAppData,
            productionRoot);

        if (_refreshTimeout <= TimeSpan.Zero || _refreshTimeout > DefaultRefreshTimeout)
            throw new ArgumentOutOfRangeException(nameof(refreshTimeout));
    }

    internal static string GetDefaultProfilePath()
    {
        return Path.Combine(
            GetLocalAppDataPath(),
            "DeepSeekSpendWidget",
            "WebView2");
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

    Task<UsageRefreshResult> IUsageRefreshSource.RefreshAsync(
        CancellationToken cancellationToken) => RefreshAsync(cancellationToken);

    internal async Task ClearLoginStateAsync(
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _operationGate.WaitAsync(cancellationToken);
        try
        {
            ThrowIfDisposed();
            await TearDownWebViewAsync();

            if (!Directory.Exists(_profilePath))
                return;

            if (!_profileDeletionValidator.IsSafe(_profilePath))
                throw new IOException("The WebView2 profile path is not safe to delete.");

            await _profileDirectoryDeleter.DeleteAsync(
                _profilePath,
                cancellationToken);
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
                window.ShowActivated = false;
                window.ShowInTaskbar = false;
                window.Opacity = 0;
                window.Left = -32000;
                window.Top = -32000;
                window.Show();
                await window.InitializeAsync(_profilePath);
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

    private static string GetLocalAppDataPath()
    {
        var localAppData = Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
            throw new InvalidOperationException("Local application data is unavailable.");

        return Path.GetFullPath(localAppData);
    }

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
    private const string WalletEndpointPrefix = "/api/v0/users/";
    private const string TokenEndpoint = "/api/v0/usage/by_api_key/amount";
    private const string CostEndpoint = "/api/v0/usage/by_api_key/cost";
    private const string CurrentUserEndpoint = "/auth-api/v0/users/current";

    internal static bool IsLoginRequired(Uri uri, int statusCode)
    {
        ArgumentNullException.ThrowIfNull(uri);
        return statusCode is 401 or 403
            && ProductionNavigationPolicy.IsAllowed(uri)
            && IsVerifiedSensitiveEndpoint(uri);
    }

    private static bool IsVerifiedSensitiveEndpoint(Uri uri)
    {
        var path = Uri.UnescapeDataString(uri.AbsolutePath);
        if (string.Equals(path, TokenEndpoint, StringComparison.Ordinal)
            || string.Equals(path, CostEndpoint, StringComparison.Ordinal)
            || string.Equals(path, CurrentUserEndpoint, StringComparison.Ordinal))
        {
            return true;
        }

        if (!path.StartsWith(WalletEndpointPrefix, StringComparison.Ordinal))
            return false;

        var accountSegment = path[WalletEndpointPrefix.Length..];
        return accountSegment.Length > 0
            && !accountSegment.Contains('/', StringComparison.Ordinal);
    }
}

internal sealed class ProfileDirectoryDeleter
{
    private static readonly TimeSpan[] RetryDelays =
    [
        TimeSpan.FromMilliseconds(50),
        TimeSpan.FromMilliseconds(100),
        TimeSpan.FromMilliseconds(200),
        TimeSpan.FromMilliseconds(400),
        TimeSpan.FromMilliseconds(800),
        TimeSpan.FromMilliseconds(1000),
    ];

    private readonly Action<string, bool> _deleteDirectory;
    private readonly Func<string, bool> _directoryExists;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    internal ProfileDirectoryDeleter(
        Action<string, bool> deleteDirectory,
        Func<string, bool> directoryExists,
        Func<TimeSpan, CancellationToken, Task> delay)
    {
        ArgumentNullException.ThrowIfNull(deleteDirectory);
        ArgumentNullException.ThrowIfNull(directoryExists);
        ArgumentNullException.ThrowIfNull(delay);
        _deleteDirectory = deleteDirectory;
        _directoryExists = directoryExists;
        _delay = delay;
    }

    internal static ProfileDirectoryDeleter CreateDefault() => new(
        static (path, recursive) => Directory.Delete(path, recursive),
        Directory.Exists,
        Task.Delay);

    internal async Task DeleteAsync(
        string profilePath,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profilePath);
        Exception? lastFailure = null;

        for (var attempt = 0; attempt <= RetryDelays.Length; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_directoryExists(profilePath))
                return;

            try
            {
                _deleteDirectory(profilePath, true);
                if (!_directoryExists(profilePath))
                    return;

                lastFailure = new IOException(
                    "The WebView2 profile directory still exists after deletion.");
            }
            catch (DirectoryNotFoundException exception)
            {
                if (!_directoryExists(profilePath))
                    return;

                lastFailure = exception;
            }
            catch (IOException exception)
            {
                lastFailure = exception;
            }
            catch (UnauthorizedAccessException exception)
            {
                lastFailure = exception;
            }

            if (!_directoryExists(profilePath))
                return;

            if (attempt == RetryDelays.Length)
                throw lastFailure ?? new IOException(
                    "The WebView2 profile directory could not be deleted.");

            await _delay(RetryDelays[attempt], cancellationToken);
        }
    }
}

internal sealed class ProductionProfileDeletionValidator
{
    private readonly string _localAppDataBoundary;
    private readonly string _productionRoot;
    private readonly Func<string, bool> _pathExists;
    private readonly Func<string, FileAttributes> _getAttributes;
    private readonly Func<string, IEnumerable<string>> _enumerateChildren;

    internal ProductionProfileDeletionValidator(
        string localAppDataBoundary,
        string productionRoot,
        Func<string, bool> pathExists,
        Func<string, FileAttributes> getAttributes,
        Func<string, IEnumerable<string>> enumerateChildren)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(localAppDataBoundary);
        ArgumentException.ThrowIfNullOrWhiteSpace(productionRoot);
        ArgumentNullException.ThrowIfNull(pathExists);
        ArgumentNullException.ThrowIfNull(getAttributes);
        ArgumentNullException.ThrowIfNull(enumerateChildren);

        if (!Path.IsPathFullyQualified(localAppDataBoundary)
            || !Path.IsPathFullyQualified(productionRoot))
        {
            throw new ArgumentException("Profile validation paths must be fully qualified.");
        }

        _localAppDataBoundary = Normalize(localAppDataBoundary);
        _productionRoot = Normalize(productionRoot);
        var expectedRoot = Normalize(Path.Combine(
            _localAppDataBoundary,
            "DeepSeekSpendWidget",
            "WebView2"));
        if (!string.Equals(
            _productionRoot,
            expectedRoot,
            StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                "The production profile root must match the dedicated WebView2 path.",
                nameof(productionRoot));
        }

        _pathExists = pathExists;
        _getAttributes = getAttributes;
        _enumerateChildren = enumerateChildren;
    }

    internal static ProductionProfileDeletionValidator CreateDefault(
        string localAppDataBoundary,
        string productionRoot) => new(
            localAppDataBoundary,
            productionRoot,
            PathExists,
            File.GetAttributes,
            Directory.EnumerateFileSystemEntries);

    internal bool IsSafe(string profilePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profilePath);
        if (!Path.IsPathFullyQualified(profilePath))
            return false;

        var candidate = Normalize(profilePath);
        if (!IsSameOrDescendant(_productionRoot, candidate))
            return false;

        var ancestorHasReparsePoint = false;
        var current = candidate;
        while (true)
        {
            if (_pathExists(current)
                && (_getAttributes(current) & FileAttributes.ReparsePoint) != 0)
            {
                ancestorHasReparsePoint = true;
            }

            if (string.Equals(
                current,
                _localAppDataBoundary,
                StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            var parent = Directory.GetParent(current)?.FullName;
            if (parent is null
                || !IsSameOrDescendant(_localAppDataBoundary, parent))
            {
                return false;
            }

            current = Normalize(parent);
        }

        if (ancestorHasReparsePoint)
            return false;

        var pending = new Stack<string>();
        var inspected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        pending.Push(candidate);
        while (pending.TryPop(out var path))
        {
            if (!inspected.Add(path) || !_pathExists(path))
                continue;

            var attributes = _getAttributes(path);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                return false;

            if ((attributes & FileAttributes.Directory) == 0)
                continue;

            foreach (var child in _enumerateChildren(path))
            {
                if (!Path.IsPathFullyQualified(child))
                    return false;

                var canonicalChild = Normalize(child);
                if (!IsSameOrDescendant(candidate, canonicalChild))
                    return false;

                pending.Push(canonicalChild);
            }
        }

        return true;
    }

    private static bool IsSameOrDescendant(string root, string candidate)
    {
        var relative = Path.GetRelativePath(root, candidate);
        return relative == "."
            || (!Path.IsPathRooted(relative)
                && !relative.Equals("..", StringComparison.Ordinal)
                && !relative.StartsWith(
                    ".." + Path.DirectorySeparatorChar,
                    StringComparison.Ordinal)
                && !relative.StartsWith(
                    ".." + Path.AltDirectorySeparatorChar,
                    StringComparison.Ordinal));
    }

    private static string Normalize(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    private static bool PathExists(string path)
    {
        try
        {
            _ = File.GetAttributes(path);
            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
    }
}
