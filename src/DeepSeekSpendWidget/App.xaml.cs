using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using DeepSeekSpendWidget.Models;
using DeepSeekSpendWidget.Services;
using DeepSeekSpendWidget.Storage;
using DeepSeekSpendWidget.ViewModels;
using MessageBox = System.Windows.MessageBox;

namespace DeepSeekSpendWidget;

public partial class App : System.Windows.Application
{
    private readonly object _settingsSaveSync = new();
    private SingleInstanceGuard? _singleInstanceGuard;
    private LocalStore? _store;
    private AppSettings? _settings;
    private WidgetViewModel? _viewModel;
    private DeepSeekSessionService? _session;
    private RefreshCoordinator? _coordinator;
    private WidgetWindow? _widgetWindow;
    private DesktopWindowPlacementService? _placement;
    private AutostartService? _autostart;
    private TrayController? _tray;
    private AppSettings? _pendingSettings;
    private Task? _settingsSaveTask;
    private Task? _shutdownTask;
    private bool _exiting;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        try
        {
            if (!SingleInstanceGuard.TryAcquire(
                    SingleInstanceGuard.ApplicationInstanceName,
                    out _singleInstanceGuard))
            {
                Shutdown();
                return;
            }

            await InitializeApplicationAsync();
        }
        catch
        {
            MessageBox.Show(
                "应用初始化失败，请重新启动后重试。",
                "DeepSeek Spend Widget",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            await RequestShutdownAsync();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        TryDispose(_tray);
        if (_placement is not null)
            _placement.PlacementInvalidated -= OnPlacementInvalidated;
        TryDispose(_placement);
        try
        {
            base.OnExit(e);
        }
        finally
        {
            TryDispose(_singleInstanceGuard);
            _singleInstanceGuard = null;
        }
    }

    private async Task InitializeApplicationAsync()
    {
        _store = new LocalStore(LocalStore.GetDefaultDatabasePath());
        await _store.InitializeAsync();
        var storedState = await _store.LoadAsync();
        _settings = storedState.Settings;

        _viewModel = new WidgetViewModel();
        _session = new DeepSeekSessionService(dispatcher: Dispatcher);
        _coordinator = new RefreshCoordinator(_session, _store, new RefreshDelay());
        var initialWidget = CreateWidgetWindow(_settings.IsTopmost);
        SetCurrentWidgetWindow(initialWidget.Window, initialWidget.Placement);

        _autostart = new AutostartService(GetExecutablePath());
        TryApplyAutostart(_settings.IsAutostartEnabled);

        _tray = new TrayController();
        _tray.ToggleVisibilityRequested += ToggleWidgetVisibilityAsync;
        _tray.RefreshRequested += RefreshNowAsync;
        _tray.TopmostChanged += ChangeTopmostAsync;
        _tray.AutostartChanged += ChangeAutostartAsync;
        _tray.LoginRequested += ShowLoginAsync;
        _tray.ClearLoginRequested += ClearLoginAsync;
        _tray.ExitRequested += RequestShutdownAsync;
        _tray.UpdateChecks(_settings);

        await _coordinator.InitializeAsync();
        if (_coordinator.CurrentSnapshot is not null)
            _viewModel.ApplySnapshot(_coordinator.CurrentSnapshot);
        _viewModel.ApplyState(_coordinator.State, _coordinator.LastSuccessfulAt);
        _coordinator.SnapshotChanged += OnSnapshotChanged;
        _coordinator.StateChanged += OnRefreshStateChanged;

        if (_settings.IsVisible)
            initialWidget.Window.Show();
        else
            initialWidget.Window.HideWithoutClosing();

        _coordinator.Start();
        _ = RefreshNowAsync();
    }

    private Task ToggleWidgetVisibilityAsync()
    {
        if (_widgetWindow is null || _settings is null || _placement is null)
            return Task.CompletedTask;

        try
        {
            if (_widgetWindow.IsVisible)
            {
                _widgetWindow.HideWithoutClosing();
                _settings.IsVisible = false;
            }
            else
            {
                _widgetWindow.ApplyPosition(_settings, SystemParameters.WorkArea);
                _placement.Apply(_settings.IsTopmost);
                _widgetWindow.Show();
                _settings.IsVisible = true;
            }

            _ = QueueSettingsSave();
        }
        catch
        {
        }

        return Task.CompletedTask;
    }

    private async Task RefreshNowAsync()
    {
        if (_coordinator is null || _exiting)
            return;

        try
        {
            await _coordinator.RefreshNowAsync();
        }
        catch (OperationCanceledException) when (_exiting)
        {
        }
        catch
        {
            ApplyStaleState();
        }
    }

    private Task ChangeTopmostAsync(bool isTopmost)
    {
        if (_settings is null || _placement is null || _widgetWindow is null)
            return Task.CompletedTask;

        try
        {
            if (_settings.IsTopmost == isTopmost)
            {
                _tray?.UpdateChecks(_settings);
                return Task.CompletedTask;
            }

            ReplaceWidgetWindow(isTopmost);
            _settings.IsTopmost = isTopmost;
            _tray?.UpdateChecks(_settings);
            _ = QueueSettingsSave();
        }
        catch
        {
            _tray?.UpdateChecks(_settings);
        }

        return Task.CompletedTask;
    }

    private Task ChangeAutostartAsync(bool isEnabled)
    {
        if (_settings is null || _autostart is null)
            return Task.CompletedTask;

        try
        {
            if (isEnabled)
                _autostart.Enable();
            else
                _autostart.Disable();

            _settings.IsAutostartEnabled = isEnabled;
            _tray?.UpdateChecks(_settings);
            _ = QueueSettingsSave();
        }
        catch
        {
            _tray?.UpdateChecks(_settings);
        }

        return Task.CompletedTask;
    }

    private async Task ShowLoginAsync()
    {
        if (_session is null || _exiting)
            return;

        try
        {
            await _session.ShowLoginAsync();
        }
        catch
        {
            ApplyStaleState();
        }
    }

    private async Task ClearLoginAsync()
    {
        if (_session is null || _viewModel is null || _exiting)
            return;

        var result = MessageBox.Show(
            "确定清除本地 DeepSeek 登录态吗？清除后需要重新登录。",
            "DeepSeek Spend Widget",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (result != MessageBoxResult.Yes)
            return;

        try
        {
            await _session.ClearLoginStateAsync();
            _viewModel.ApplyState(RefreshState.LoginRequired, null);
        }
        catch
        {
            ApplyStaleState();
        }
    }

    private Task RequestShutdownAsync()
    {
        if (_shutdownTask is not null)
            return _shutdownTask;

        _exiting = true;
        _shutdownTask = ShutdownCoreAsync();
        return _shutdownTask;
    }

    private async Task ShutdownCoreAsync()
    {
        if (_coordinator is not null)
        {
            _coordinator.SnapshotChanged -= OnSnapshotChanged;
            _coordinator.StateChanged -= OnRefreshStateChanged;
            try
            {
                await _coordinator.DisposeAsync();
            }
            catch
            {
            }
        }

        TryDispose(_tray);
        _tray = null;
        ReleaseWidgetWindow(_widgetWindow, _placement);
        _widgetWindow = null;
        _placement = null;

        if (_session is not null)
        {
            try
            {
                await _session.DisposeAsync();
            }
            catch
            {
            }
        }

        try
        {
            await QueueSettingsSave();
        }
        catch
        {
        }

        Shutdown();
    }

    private (WidgetWindow Window, DesktopWindowPlacementService Placement)
        CreateWidgetWindow(bool isTopmost)
    {
        if (_viewModel is null || _settings is null)
            throw new InvalidOperationException("Widget state has not been initialized.");

        var window = new WidgetWindow(_viewModel);
        DesktopWindowPlacementService? placement = null;
        try
        {
            window.ApplyPosition(_settings, SystemParameters.WorkArea);
            _ = new WindowInteropHelper(window).EnsureHandle();
            placement = new DesktopWindowPlacementService(window);
            placement.Apply(isTopmost);
            return (window, placement);
        }
        catch
        {
            TryDispose(placement);
            TryCloseWindow(window);
            throw;
        }
    }

    private void ReplaceWidgetWindow(bool isTopmost)
    {
        if (_widgetWindow is null || _placement is null || _settings is null)
            throw new InvalidOperationException("Widget window has not been initialized.");

        _settings.Left = _widgetWindow.Left;
        _settings.Top = _widgetWindow.Top;
        _viewModel!.IsTokenPopupOpen = false;

        var replacement = CreateWidgetWindow(isTopmost);
        try
        {
            if (_settings.IsVisible)
                replacement.Window.Show();
        }
        catch
        {
            ReleaseWidgetWindow(replacement.Window, replacement.Placement);
            throw;
        }

        var oldWindow = _widgetWindow;
        var oldPlacement = _placement;
        SetCurrentWidgetWindow(replacement.Window, replacement.Placement);
        ReleaseWidgetWindow(oldWindow, oldPlacement);
    }

    private void SetCurrentWidgetWindow(
        WidgetWindow window,
        DesktopWindowPlacementService placement)
    {
        window.PositionChanged += OnWidgetPositionChanged;
        window.Closing += OnWidgetClosing;
        window.Activated += OnWidgetActivated;
        placement.PlacementInvalidated += OnPlacementInvalidated;

        _widgetWindow = window;
        _placement = placement;
        MainWindow = window;
    }

    private void ReleaseWidgetWindow(
        WidgetWindow? window,
        DesktopWindowPlacementService? placement)
    {
        if (window is not null)
        {
            window.PositionChanged -= OnWidgetPositionChanged;
            window.Closing -= OnWidgetClosing;
            window.Activated -= OnWidgetActivated;
        }
        if (placement is not null)
            placement.PlacementInvalidated -= OnPlacementInvalidated;

        TryDispose(placement);
        if (window is not null)
            TryCloseWindow(window);
    }

    private static void TryCloseWindow(Window window)
    {
        try
        {
            window.Close();
        }
        catch
        {
        }
    }

    private void OnWidgetPositionChanged(
        object? sender,
        WindowPositionChangedEventArgs e)
    {
        if (_settings is null || _exiting)
            return;

        _settings.Left = e.Left;
        _settings.Top = e.Top;
        _ = QueueSettingsSave();
    }

    private void OnWidgetClosing(object? sender, CancelEventArgs e)
    {
        if (_exiting || _widgetWindow is null || _settings is null)
            return;

        e.Cancel = true;
        _widgetWindow.HideWithoutClosing();
        _settings.IsVisible = false;
        _ = QueueSettingsSave();
    }

    private void OnWidgetActivated(object? sender, EventArgs e)
    {
        if (_exiting || _placement is null || _settings is null)
            return;

        try
        {
            _placement.Apply(_settings.IsTopmost);
        }
        catch
        {
        }
    }

    private void OnPlacementInvalidated(object? sender, EventArgs e) =>
        PostToDispatcher(ReapplyPlacementAndPosition);

    private void ReapplyPlacementAndPosition()
    {
        if (_exiting
            || _placement is null
            || _widgetWindow is null
            || _settings is null)
        {
            return;
        }

        try
        {
            _widgetWindow.ApplyPosition(_settings, SystemParameters.WorkArea);
            _placement.Apply(_settings.IsTopmost);
            _settings.Left = _widgetWindow.Left;
            _settings.Top = _widgetWindow.Top;
            _ = QueueSettingsSave();
        }
        catch
        {
        }
    }

    private void OnSnapshotChanged(WidgetSnapshot snapshot) =>
        PostToDispatcher(() => _viewModel?.ApplySnapshot(snapshot));

    private void OnRefreshStateChanged(RefreshState state) =>
        PostToDispatcher(() =>
            _viewModel?.ApplyState(state, _coordinator?.LastSuccessfulAt));

    private void PostToDispatcher(Action action)
    {
        if (_exiting || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
            return;

        _ = Dispatcher.BeginInvoke(DispatcherPriority.DataBind, () =>
        {
            if (!_exiting)
                action();
        });
    }

    private void ApplyStaleState()
    {
        if (_viewModel is null || _exiting)
            return;

        if (Dispatcher.CheckAccess())
            _viewModel.ApplyState(RefreshState.Stale, _coordinator?.LastSuccessfulAt);
        else
            PostToDispatcher(() =>
                _viewModel.ApplyState(RefreshState.Stale, _coordinator?.LastSuccessfulAt));
    }

    private void TryApplyAutostart(bool isEnabled)
    {
        try
        {
            if (isEnabled)
                _autostart!.Enable();
            else
                _autostart!.Disable();
        }
        catch
        {
            // Keep the persisted preference and continue without administrator access.
        }
    }

    private Task QueueSettingsSave()
    {
        if (_store is null || _settings is null)
            return Task.CompletedTask;

        lock (_settingsSaveSync)
        {
            _pendingSettings = CopySettings(_settings);
            if (_settingsSaveTask is null || _settingsSaveTask.IsCompleted)
                _settingsSaveTask = SavePendingSettingsAsync();
            return _settingsSaveTask;
        }
    }

    private async Task SavePendingSettingsAsync()
    {
        while (true)
        {
            AppSettings? snapshot;
            lock (_settingsSaveSync)
            {
                snapshot = _pendingSettings;
                _pendingSettings = null;
                if (snapshot is null)
                    return;
            }

            try
            {
                await _store!.SaveSettingsAsync(snapshot);
            }
            catch
            {
                // Local persistence failures do not terminate the widget or tray loop.
            }
        }
    }

    private static AppSettings CopySettings(AppSettings settings) => new()
    {
        IsVisible = settings.IsVisible,
        IsTopmost = settings.IsTopmost,
        IsAutostartEnabled = settings.IsAutostartEnabled,
        Left = settings.Left,
        Top = settings.Top,
    };

    private static void TryDispose(IDisposable? disposable)
    {
        try
        {
            disposable?.Dispose();
        }
        catch
        {
        }
    }

    private static string GetExecutablePath()
    {
        var executablePath = Environment.ProcessPath
            ?? Process.GetCurrentProcess().MainModule?.FileName;
        if (string.IsNullOrWhiteSpace(executablePath))
            throw new InvalidOperationException("The executable path is unavailable.");

        return Path.GetFullPath(executablePath);
    }
}
