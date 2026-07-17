namespace DeepSeekSpendWidget.Services;

internal sealed class RetrySchedule
{
    private static readonly TimeSpan[] Delays =
    [
        TimeSpan.FromMinutes(1),
        TimeSpan.FromMinutes(2),
        TimeSpan.FromMinutes(5),
        TimeSpan.FromMinutes(10),
        TimeSpan.FromMinutes(15),
    ];

    private int _index;

    internal TimeSpan Current => Delays[_index];

    internal TimeSpan NextFailure()
    {
        var delay = Current;
        if (_index < Delays.Length - 1)
            _index++;
        return delay;
    }

    internal void Reset()
    {
        _index = 0;
    }
}
