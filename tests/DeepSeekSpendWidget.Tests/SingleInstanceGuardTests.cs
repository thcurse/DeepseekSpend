using DeepSeekSpendWidget.Services;

namespace DeepSeekSpendWidget.Tests;

public sealed class SingleInstanceGuardTests
{
    [Fact]
    public void First_acquire_succeeds_second_fails_and_acquire_succeeds_after_dispose()
    {
        var instanceName = $"DeepSeekSpendWidget.Tests.{Guid.NewGuid():N}";

        Assert.True(SingleInstanceGuard.TryAcquire(instanceName, out var first));
        Assert.NotNull(first);
        Assert.False(SingleInstanceGuard.TryAcquire(instanceName, out var second));
        Assert.Null(second);

        first.Dispose();

        Assert.True(SingleInstanceGuard.TryAcquire(instanceName, out var reacquired));
        reacquired!.Dispose();
    }

    [Fact]
    public void Dispose_is_idempotent()
    {
        var instanceName = $"DeepSeekSpendWidget.Tests.{Guid.NewGuid():N}";
        Assert.True(SingleInstanceGuard.TryAcquire(instanceName, out var guard));

        guard!.Dispose();
        guard.Dispose();
    }
}
