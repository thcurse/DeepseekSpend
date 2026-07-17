using System.Windows;
using DeepSeekSpendWidget.Services;

namespace DeepSeekSpendWidget.Tests;

public sealed class WindowPositionHelperTests
{
    private static readonly Rect WorkArea = new(100, 50, 1200, 800);

    [Fact]
    public void Restore_keeps_a_valid_position()
    {
        var restored = WindowPositionHelper.Restore(320, 240, 620, 118, WorkArea);

        Assert.Equal(new Point(320, 240), restored);
    }

    [Fact]
    public void Restore_clamps_a_position_beyond_the_right_and_bottom_edges()
    {
        var restored = WindowPositionHelper.Restore(1000, 800, 620, 118, WorkArea);

        Assert.Equal(new Point(680, 732), restored);
    }

    [Fact]
    public void Restore_clamps_a_position_beyond_the_left_and_top_edges()
    {
        var restored = WindowPositionHelper.Restore(-500, -400, 620, 118, WorkArea);

        Assert.Equal(new Point(100, 50), restored);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(double.NaN, 200.0)]
    [InlineData(200.0, double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity, double.NaN)]
    public void Restore_uses_the_bottom_right_margin_for_missing_or_non_finite_coordinates(
        double? left,
        double? top)
    {
        var restored = WindowPositionHelper.Restore(left, top, 620, 118, WorkArea, margin: 24);

        Assert.Equal(new Point(656, 708), restored);
    }

    [Fact]
    public void Restore_uses_the_work_area_origin_when_the_window_is_larger()
    {
        var restored = WindowPositionHelper.Restore(500, 400, 1400, 900, WorkArea);

        Assert.Equal(new Point(WorkArea.Left, WorkArea.Top), restored);
        Assert.True(double.IsFinite(restored.X));
        Assert.True(double.IsFinite(restored.Y));
    }

    [Theory]
    [InlineData(0, 118)]
    [InlineData(-1, 118)]
    [InlineData(620, 0)]
    [InlineData(620, -1)]
    public void Restore_rejects_non_positive_window_dimensions(double width, double height)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            WindowPositionHelper.Restore(100, 50, width, height, WorkArea));
    }

    [Theory]
    [InlineData(double.NaN, 118.0)]
    [InlineData(double.PositiveInfinity, 118.0)]
    [InlineData(620.0, double.NaN)]
    [InlineData(620.0, double.NegativeInfinity)]
    public void Restore_rejects_non_finite_window_dimensions(
        double width,
        double height)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            WindowPositionHelper.Restore(100, 50, width, height, WorkArea));
    }

    [Theory]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Restore_rejects_an_invalid_margin(double margin)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            WindowPositionHelper.Restore(100, 50, 620, 118, WorkArea, margin));
    }

    [Fact]
    public void Restore_rejects_an_empty_work_area()
    {
        Assert.Throws<ArgumentException>(() =>
            WindowPositionHelper.Restore(100, 50, 620, 118, Rect.Empty));
    }

    [Fact]
    public void Restore_rejects_a_non_finite_work_area()
    {
        var nonFiniteWorkArea = new Rect(double.NaN, 0, 1200, 800);

        Assert.Throws<ArgumentException>(() =>
            WindowPositionHelper.Restore(100, 50, 620, 118, nonFiniteWorkArea));
    }

    [Fact]
    public void Restore_rejects_a_work_area_whose_bounds_overflow()
    {
        var overflowingWorkArea = new Rect(
            double.MaxValue,
            double.MaxValue,
            double.MaxValue,
            double.MaxValue);

        Assert.Throws<ArgumentException>(() =>
            WindowPositionHelper.Restore(null, null, 620, 118, overflowingWorkArea));
    }
}
