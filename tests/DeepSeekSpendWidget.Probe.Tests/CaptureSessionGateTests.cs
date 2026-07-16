using DeepSeekSpendWidget.Probe.Probe;

namespace DeepSeekSpendWidget.Probe.Tests;

public sealed class CaptureSessionGateTests
{
    [Fact]
    public void Start_allows_a_ticket_to_be_acquired_and_published()
    {
        using var gate = new CaptureSessionGate();

        Assert.False(gate.TryGetTicket(out _));

        gate.Start();

        Assert.True(gate.TryGetTicket(out var ticket));
        gate.Start();
        Assert.True(gate.CanPublish(ticket));
    }

    [Fact]
    public void Stop_invalidates_the_current_ticket()
    {
        using var gate = new CaptureSessionGate();
        gate.Start();
        Assert.True(gate.TryGetTicket(out var ticket));

        gate.Stop();

        Assert.False(gate.CanPublish(ticket));
        Assert.False(gate.TryGetTicket(out _));
    }

    [Fact]
    public void Restart_invalidates_the_old_ticket_but_allows_the_new_ticket()
    {
        using var gate = new CaptureSessionGate();
        gate.Start();
        Assert.True(gate.TryGetTicket(out var oldTicket));
        gate.Stop();

        gate.Start();

        Assert.True(gate.TryGetTicket(out var newTicket));
        Assert.False(gate.CanPublish(oldTicket));
        Assert.True(gate.CanPublish(newTicket));
    }

    [Fact]
    public void Dispose_invalidates_the_current_ticket_and_prevents_restart()
    {
        var gate = new CaptureSessionGate();
        gate.Start();
        Assert.True(gate.TryGetTicket(out var ticket));

        gate.Dispose();
        gate.Dispose();

        Assert.False(gate.CanPublish(ticket));
        Assert.False(gate.TryGetTicket(out _));
        Assert.Throws<ObjectDisposedException>(() => gate.Start());
    }
}
