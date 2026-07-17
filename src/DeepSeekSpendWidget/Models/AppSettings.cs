namespace DeepSeekSpendWidget.Models;

internal sealed record AppSettings
{
    internal static AppSettings Default => new();

    public bool IsVisible { get; set; } = true;

    public bool IsTopmost { get; set; }

    public bool IsAutostartEnabled { get; set; } = true;

    public double? Left { get; set; }

    public double? Top { get; set; }
}
