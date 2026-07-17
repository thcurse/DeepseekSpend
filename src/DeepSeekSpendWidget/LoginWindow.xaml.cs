using System.ComponentModel;
using System.IO;
using System.Windows;
using DeepSeekSpendWidget.Probe.Probe;
using Microsoft.Web.WebView2.Core;

namespace DeepSeekSpendWidget;

internal partial class LoginWindow : Window
{
    private static readonly Uri HomeUri = new("https://platform.deepseek.com/");
    private static readonly Uri UsageUri = new("https://platform.deepseek.com/usage");

    private string? _profilePath;
    private bool _allowClose;
    private bool _initialized;
    private bool _shownForLogin;

    internal LoginWindow()
    {
        InitializeComponent();
        Closing += OnClosing;
    }

    internal CoreWebView2 CoreWebView2
    {
        get
        {
            Dispatcher.VerifyAccess();
            return Browser.CoreWebView2
                ?? throw new InvalidOperationException("WebView2 has not been initialized.");
        }
    }

    internal Uri? CurrentUri
    {
        get
        {
            Dispatcher.VerifyAccess();
            var source = Browser.CoreWebView2?.Source;
            return Uri.TryCreate(source ?? Browser.Source?.AbsoluteUri, UriKind.Absolute, out var uri)
                ? uri
                : null;
        }
    }

    internal async Task InitializeAsync(string profilePath)
    {
        Dispatcher.VerifyAccess();
        ArgumentException.ThrowIfNullOrWhiteSpace(profilePath);

        var fullProfilePath = Path.GetFullPath(profilePath);
        if (_initialized)
        {
            if (!string.Equals(_profilePath, fullProfilePath, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The login window already uses another profile.");
            return;
        }

        var environment = await CoreWebView2Environment.CreateAsync(
            userDataFolder: fullProfilePath);
        await Browser.EnsureCoreWebView2Async(environment);
        Browser.CoreWebView2.Settings.AreDevToolsEnabled = false;
        Browser.CoreWebView2.NavigationStarting += OnNavigationStarting;
        _profilePath = fullProfilePath;
        _initialized = true;
    }

    internal void ShowForLogin()
    {
        Dispatcher.VerifyAccess();
        EnsureInitialized();

        if (!IsUsagePage(CurrentUri))
            Browser.Source = HomeUri;

        if (!_shownForLogin)
        {
            var workArea = SystemParameters.WorkArea;
            Left = workArea.Left + Math.Max(0, (workArea.Width - Width) / 2);
            Top = workArea.Top + Math.Max(0, (workArea.Height - Height) / 2);
            _shownForLogin = true;
        }

        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
    }

    internal void NavigateToUsageOrReload()
    {
        Dispatcher.VerifyAccess();
        EnsureInitialized();

        if (IsUsagePage(CurrentUri))
            CoreWebView2.Reload();
        else
            Browser.Source = UsageUri;
    }

    internal void CloseForShutdown()
    {
        Dispatcher.VerifyAccess();
        if (_allowClose)
            return;

        _allowClose = true;
        if (Browser.CoreWebView2 is not null)
            Browser.CoreWebView2.NavigationStarting -= OnNavigationStarting;
        Browser.Dispose();
        Close();
    }

    private void OnNavigationStarting(
        object? sender,
        CoreWebView2NavigationStartingEventArgs args)
    {
        if (!Uri.TryCreate(args.Uri, UriKind.Absolute, out var uri)
            || !ProductionNavigationPolicy.IsAllowed(uri))
        {
            args.Cancel = true;
        }
    }

    private void OnClosing(object? sender, CancelEventArgs args)
    {
        if (_allowClose)
            return;

        args.Cancel = true;
        Hide();
    }

    private void EnsureInitialized()
    {
        if (!_initialized)
            throw new InvalidOperationException("WebView2 has not been initialized.");
    }

    private static bool IsUsagePage(Uri? uri)
    {
        return uri is not null
            && ProductionNavigationPolicy.IsAllowed(uri)
            && string.Equals(
                uri.AbsolutePath.TrimEnd('/'),
                "/usage",
                StringComparison.OrdinalIgnoreCase);
    }
}

internal static class ProductionNavigationPolicy
{
    internal static bool IsAllowed(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        return DeepSeekHostPolicy.IsAllowed(uri)
            && string.Equals(
                uri.Host,
                "platform.deepseek.com",
                StringComparison.OrdinalIgnoreCase);
    }
}
