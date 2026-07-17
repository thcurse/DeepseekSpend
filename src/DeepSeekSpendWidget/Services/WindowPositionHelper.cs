using Point = System.Windows.Point;
using Rect = System.Windows.Rect;

namespace DeepSeekSpendWidget.Services;

internal static class WindowPositionHelper
{
    internal static Point Restore(
        double? left,
        double? top,
        double width,
        double height,
        Rect workArea,
        double margin = 12)
    {
        if (!double.IsFinite(width) || width <= 0)
            throw new ArgumentOutOfRangeException(nameof(width));
        if (!double.IsFinite(height) || height <= 0)
            throw new ArgumentOutOfRangeException(nameof(height));
        if (!IsValidWorkArea(workArea))
            throw new ArgumentException("The work area must be non-empty and finite.", nameof(workArea));
        if (!double.IsFinite(margin) || margin < 0)
            throw new ArgumentOutOfRangeException(nameof(margin));

        var maximumLeft = workArea.Left + Math.Max(0, workArea.Width - width);
        var maximumTop = workArea.Top + Math.Max(0, workArea.Height - height);

        if (!IsFinite(left) || !IsFinite(top))
        {
            return new Point(
                Math.Max(workArea.Left, maximumLeft - margin),
                Math.Max(workArea.Top, maximumTop - margin));
        }

        return new Point(
            Math.Clamp(left!.Value, workArea.Left, maximumLeft),
            Math.Clamp(top!.Value, workArea.Top, maximumTop));
    }

    private static bool IsFinite(double? value) =>
        value.HasValue && double.IsFinite(value.Value);

    private static bool IsValidWorkArea(Rect workArea) =>
        !workArea.IsEmpty
        && workArea.Width > 0
        && workArea.Height > 0
        && double.IsFinite(workArea.Left)
        && double.IsFinite(workArea.Top)
        && double.IsFinite(workArea.Width)
        && double.IsFinite(workArea.Height)
        && double.IsFinite(workArea.Right)
        && double.IsFinite(workArea.Bottom);
}
