using System.Drawing;
using DeepSeekSpendWidget.Models;
using Forms = System.Windows.Forms;

namespace DeepSeekSpendWidget.Services;

internal sealed class TrayController : IDisposable
{
    private readonly Forms.NotifyIcon _notifyIcon;
    private readonly Forms.ContextMenuStrip _menu;
    private readonly Forms.ToolStripMenuItem _topmostItem;
    private readonly Forms.ToolStripMenuItem _autostartItem;
    private bool _disposed;

    internal TrayController()
    {
        _menu = new Forms.ContextMenuStrip();
        _menu.Items.Add(CreateActionItem(
            "显示/隐藏小组件",
            () => ToggleVisibilityRequested));
        _menu.Items.Add(CreateActionItem("立即刷新", () => RefreshRequested));
        _menu.Items.Add(new Forms.ToolStripSeparator());

        _topmostItem = new Forms.ToolStripMenuItem("始终置顶")
        {
            CheckOnClick = true,
        };
        _topmostItem.Click += async (_, _) =>
            await InvokeSafelyAsync(TopmostChanged, _topmostItem.Checked);
        _menu.Items.Add(_topmostItem);

        _autostartItem = new Forms.ToolStripMenuItem("开机自动启动")
        {
            CheckOnClick = true,
            Checked = true,
        };
        _autostartItem.Click += async (_, _) =>
            await InvokeSafelyAsync(AutostartChanged, _autostartItem.Checked);
        _menu.Items.Add(_autostartItem);
        _menu.Items.Add(new Forms.ToolStripSeparator());
        _menu.Items.Add(CreateActionItem(
            "登录/重新登录 DeepSeek",
            () => LoginRequested));
        _menu.Items.Add(CreateActionItem(
            "清除本地登录态",
            () => ClearLoginRequested));
        _menu.Items.Add(new Forms.ToolStripSeparator());
        _menu.Items.Add(CreateActionItem("退出", () => ExitRequested));

        _notifyIcon = new Forms.NotifyIcon
        {
            ContextMenuStrip = _menu,
            Icon = SystemIcons.Application,
            Text = "DeepSeek Spend Widget",
            Visible = true,
        };
        _notifyIcon.DoubleClick += async (_, _) =>
            await InvokeSafelyAsync(ToggleVisibilityRequested);
    }

    internal event Func<Task>? ToggleVisibilityRequested;

    internal event Func<Task>? RefreshRequested;

    internal event Func<bool, Task>? TopmostChanged;

    internal event Func<bool, Task>? AutostartChanged;

    internal event Func<Task>? LoginRequested;

    internal event Func<Task>? ClearLoginRequested;

    internal event Func<Task>? ExitRequested;

    internal void UpdateChecks(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (_disposed)
            return;

        _topmostItem.Checked = settings.IsTopmost;
        _autostartItem.Checked = settings.IsAutostartEnabled;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        _notifyIcon.Visible = false;
        _notifyIcon.ContextMenuStrip = null;
        _notifyIcon.Dispose();
        _menu.Dispose();
    }

    private Forms.ToolStripMenuItem CreateActionItem(
        string text,
        Func<Func<Task>?> callbackAccessor)
    {
        var item = new Forms.ToolStripMenuItem(text);
        item.Click += async (_, _) => await InvokeSafelyAsync(callbackAccessor());
        return item;
    }

    private static async Task InvokeSafelyAsync(Func<Task>? callback)
    {
        if (callback is null)
            return;

        try
        {
            await callback();
        }
        catch
        {
            // Application callbacks own state/error handling. Never tear down the tray loop.
        }
    }

    private static async Task InvokeSafelyAsync(
        Func<bool, Task>? callback,
        bool value)
    {
        if (callback is null)
            return;

        try
        {
            await callback(value);
        }
        catch
        {
            // Application callbacks own state/error handling. Never tear down the tray loop.
        }
    }
}
