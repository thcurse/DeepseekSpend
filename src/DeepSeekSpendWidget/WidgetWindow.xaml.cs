using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using DeepSeekSpendWidget.Models;
using DeepSeekSpendWidget.Services;
using DeepSeekSpendWidget.ViewModels;
using ButtonBase = System.Windows.Controls.Primitives.ButtonBase;
using Rect = System.Windows.Rect;

namespace DeepSeekSpendWidget;

internal partial class WidgetWindow : Window
{
    private readonly WidgetViewModel _viewModel;

    internal WidgetWindow(WidgetViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);

        _viewModel = viewModel;
        InitializeComponent();
        DataContext = viewModel;
    }

    internal event EventHandler<WindowPositionChangedEventArgs>? PositionChanged;

    internal void ApplyPosition(AppSettings settings, Rect workArea)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var restored = WindowPositionHelper.Restore(
            settings.Left,
            settings.Top,
            Width,
            Height,
            workArea,
            margin: 24);
        Left = restored.X;
        Top = restored.Y;
    }

    internal void HideWithoutClosing()
    {
        _viewModel.IsTokenPopupOpen = false;
        Hide();
    }

    private void OnWindowPreviewMouseLeftButtonDown(
        object sender,
        MouseButtonEventArgs e)
    {
        var source = e.OriginalSource as DependencyObject;
        if (_viewModel.IsTokenPopupOpen
            && !IsInsideElement(source, TokenToggle))
        {
            _viewModel.IsTokenPopupOpen = false;
        }

        if (e.LeftButton != MouseButtonState.Pressed || IsInsideButton(source))
        {
            return;
        }

        DragMove();
        PositionChanged?.Invoke(
            this,
            new WindowPositionChangedEventArgs(Left, Top));
    }

    private void OnTokenTogglePreviewMouseLeftButtonDown(
        object sender,
        MouseButtonEventArgs e)
    {
        if (!_viewModel.IsTokenPopupOpen)
            return;

        _viewModel.IsTokenPopupOpen = false;
        e.Handled = true;
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        _viewModel.IsTokenPopupOpen = false;
    }

    private void OnTokenPopupClosed(object? sender, EventArgs e)
    {
        _viewModel.IsTokenPopupOpen = false;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var handle = new WindowInteropHelper(this).Handle;
        var extendedStyle = NativeMethods.GetWindowLongPtr(
            handle,
            NativeMethods.GwlExStyle).ToInt64();
        extendedStyle |= NativeMethods.WsExToolWindow;
        extendedStyle &= ~NativeMethods.WsExAppWindow;
        _ = NativeMethods.SetWindowLongPtr(
            handle,
            NativeMethods.GwlExStyle,
            new IntPtr(extendedStyle));
    }

    private bool IsInsideButton(DependencyObject? source)
    {
        for (var current = source;
             current is not null && !ReferenceEquals(current, this);
             current = VisualTreeHelper.GetParent(current))
        {
            if (current is ButtonBase)
                return true;
        }

        return false;
    }

    private bool IsInsideElement(
        DependencyObject? source,
        DependencyObject element)
    {
        for (var current = source;
             current is not null && !ReferenceEquals(current, this);
             current = VisualTreeHelper.GetParent(current))
        {
            if (ReferenceEquals(current, element))
                return true;
        }

        return false;
    }

    private static class NativeMethods
    {
        internal const int GwlExStyle = -20;
        internal const long WsExToolWindow = 0x00000080L;
        internal const long WsExAppWindow = 0x00040000L;

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
        internal static extern IntPtr GetWindowLongPtr(IntPtr windowHandle, int index);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
        internal static extern IntPtr SetWindowLongPtr(
            IntPtr windowHandle,
            int index,
            IntPtr newValue);
    }
}

internal sealed class WindowPositionChangedEventArgs : EventArgs
{
    internal WindowPositionChangedEventArgs(double left, double top)
    {
        Left = left;
        Top = top;
    }

    internal double Left { get; }

    internal double Top { get; }
}
