using DeepSeekSpendWidget.Services;

namespace DeepSeekSpendWidget.Tests;

public sealed class RetryScheduleTests
{
    [Fact]
    public void Failures_follow_bounded_retry_sequence()
    {
        var schedule = new RetrySchedule();

        Assert.Equal(TimeSpan.FromMinutes(1), schedule.Current);
        Assert.Equal(
            new[] { 1d, 2d, 5d, 10d, 15d, 15d },
            Enumerable.Range(0, 6)
                .Select(_ => schedule.NextFailure().TotalMinutes));
        Assert.Equal(TimeSpan.FromMinutes(15), schedule.Current);
    }

    [Fact]
    public void Reset_returns_schedule_to_first_delay()
    {
        var schedule = new RetrySchedule();
        _ = schedule.NextFailure();
        _ = schedule.NextFailure();

        schedule.Reset();

        Assert.Equal(TimeSpan.FromMinutes(1), schedule.Current);
        Assert.Equal(TimeSpan.FromMinutes(1), schedule.NextFailure());
        Assert.Equal(TimeSpan.FromMinutes(2), schedule.Current);
    }
}
