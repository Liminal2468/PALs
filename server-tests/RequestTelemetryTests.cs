using Mentos.Host.Webend;

namespace Palsys.Server.Tests;

public sealed class RequestTelemetryTests
{
    [Fact]
    public void SnapshotAggregatesIncomingAndOutgoingCallsByMethod()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.Parse("2026-12-07T00:00:00Z"));
        var telemetry = new RequestTelemetryStore(clock);

        telemetry.RecordIncoming(TimeSpan.FromMilliseconds(10));
        telemetry.RecordIncoming(TimeSpan.FromMilliseconds(30));
        telemetry.RecordOutgoing(HttpMethod.Get, TimeSpan.FromMilliseconds(20));
        telemetry.RecordOutgoing(HttpMethod.Post, TimeSpan.FromMilliseconds(40));
        telemetry.RecordOutgoing(HttpMethod.Delete, TimeSpan.FromMilliseconds(60));
        telemetry.RecordOutgoing(HttpMethod.Options, TimeSpan.FromMilliseconds(5));

        var snapshot = telemetry.GetSnapshot();

        Assert.Equal(2, snapshot.Incoming.Count);
        Assert.Equal(20d, snapshot.Incoming.AverageMilliseconds);
        Assert.Equal(1, snapshot.Reads.Count);
        Assert.Equal(20d, snapshot.Reads.AverageMilliseconds);
        Assert.Equal(2, snapshot.Writes.Count);
        Assert.Equal(50d, snapshot.Writes.AverageMilliseconds);
        Assert.Equal(4, snapshot.Outgoing.Count);
        Assert.Equal(31.3d, snapshot.Outgoing.AverageMilliseconds);
    }

    [Fact]
    public void SnapshotDropsSamplesOutsideTheRollingWindow()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.Parse("2026-12-07T00:00:00Z"));
        var telemetry = new RequestTelemetryStore(clock);
        telemetry.RecordOutgoing(HttpMethod.Get, TimeSpan.FromMilliseconds(12));

        clock.Advance(TimeSpan.FromSeconds(RequestTelemetryStore.WindowSeconds));
        var snapshot = telemetry.GetSnapshot();

        Assert.Equal(0, snapshot.Reads.Count);
        Assert.Null(snapshot.Reads.AverageMilliseconds);
    }

    private sealed class ManualTimeProvider(DateTimeOffset initialTime) : TimeProvider
    {
        private DateTimeOffset utcNow = initialTime;

        public override DateTimeOffset GetUtcNow() => utcNow;

        public void Advance(TimeSpan duration) => utcNow += duration;
    }
}
