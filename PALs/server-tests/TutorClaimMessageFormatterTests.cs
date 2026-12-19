using Palsys.Server.Data;

namespace Palsys.Server.Tests;

public sealed class TutorClaimMessageFormatterTests
{
    [Fact]
    public void UsesTodayWhenTheSessionStartIsOnTheCurrentPhtDate()
    {
        var nowUtc = new DateTime(2026, 12, 15, 0, 33, 0, DateTimeKind.Utc);
        var scheduledStartUtc = new DateTime(2026, 12, 15, 6, 0, 0, DateTimeKind.Utc);

        var message = TutorClaimMessageFormatter.Format("Mathematics", scheduledStartUtc, nowUtc);

        Assert.Equal(
            "I have accepted your request for Mathematics and I am available today at 2:00 PM (PHT).",
            message);
    }

    [Fact]
    public void UsesThePhtCalendarDateWhenTheSessionIsOnAnotherDay()
    {
        var nowUtc = new DateTime(2026, 12, 15, 0, 33, 0, DateTimeKind.Utc);
        var scheduledStartUtc = new DateTime(2026, 12, 16, 6, 0, 0, DateTimeKind.Utc);

        var message = TutorClaimMessageFormatter.Format("Mathematics", scheduledStartUtc, nowUtc);

        Assert.Equal(
            "I have accepted your request for Mathematics and I am available later on 16-12-2026 at 2:00 PM (PHT).",
            message);
    }

    [Fact]
    public void UsesThePhtDateAcrossUtcMidnight()
    {
        var nowUtc = new DateTime(2026, 12, 15, 15, 30, 0, DateTimeKind.Utc);
        var scheduledStartUtc = new DateTime(2026, 12, 15, 17, 0, 0, DateTimeKind.Utc);

        var message = TutorClaimMessageFormatter.Format("Mathematics", scheduledStartUtc, nowUtc);

        Assert.Equal(
            "I have accepted your request for Mathematics and I am available later on 16-12-2026 at 1:00 AM (PHT).",
            message);
    }
}
