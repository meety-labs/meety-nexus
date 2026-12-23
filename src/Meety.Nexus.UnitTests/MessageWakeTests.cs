using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Notifications;

namespace Meety.Nexus.UnitTests;

public sealed class MessageWakeTests
{
    private static readonly DateTimeOffset s_now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(-60, -40, null, null, 0, true)] // Away for a minute, a message after it.
    [InlineData(-20, -40, null, null, 0, false)] // Connected 20 seconds ago.
    [InlineData(-60, -90, null, null, 0, false)] // The message came while it was connected.
    [InlineData(-60, -40, 5L, -45, 0, false)] // Woken for it already, not read since.
    [InlineData(-60, -40, 5L, -70, 0, true)] // Woken before it was last connected.
    [InlineData(-60, -40, 3L, -45, 0, true)] // Read past the last wake: read up to 4.
    [InlineData(-60, -40, null, null, MessageWakeWorker.QuotaPerHour, false)] // The quota is used up.
    public void Due_OnlyAfterTheDelay_OncePerConversationUntilRead_AndWithinTheQuota(
        int connectedSeconds, int messageSeconds, long? sentSequence, int? sentSeconds, int lastHour, bool due)
    {
        MessageWake wake = new(Guid.NewGuid(), Guid.NewGuid(), 7, s_now.AddSeconds(messageSeconds), 4, Guid.NewGuid(), "test", 1, 1, "r");
        MessageWakeWorker.Sent? sent = sentSequence is { } sequence ? new(sequence, s_now.AddSeconds(sentSeconds!.Value)) : null;

        Assert.Equal(due, MessageWakeWorker.Due(wake, s_now.AddSeconds(connectedSeconds), sent, lastHour, s_now));
    }

    [Fact]
    public void Connections_CountFromTheStart_AreNowWhileOpen_AndTheLastCloseAfter()
    {
        Clock time = new(s_now);
        DeviceConnections connections = new(time);
        Guid device = Guid.NewGuid();
        time.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(s_now, connections.LastConnected(device));

        connections.Opened(device);
        connections.Opened(device); // A second tab.
        time.Advance(TimeSpan.FromMinutes(1));
        connections.Closed(device);
        Assert.Equal(time.GetUtcNow(), connections.LastConnected(device));
        time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(time.GetUtcNow(), connections.LastConnected(device));

        DateTimeOffset closed = time.GetUtcNow();
        connections.Closed(device);
        time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(closed, connections.LastConnected(device));
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}
