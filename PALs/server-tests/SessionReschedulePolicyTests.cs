using Palsys.Server.Data;

namespace Palsys.Server.Tests;

public sealed class SessionReschedulePolicyTests
{
    [Fact]
    public void TutorCanRescheduleDuringFirstFiveMinutesWithinSixteenDayHorizon()
    {
        var created = DateTime.UtcNow;
        var now = created.AddMinutes(5);

        Assert.True(SessionReschedulePolicy.CanReschedule(
            "tutor", created, created.AddDays(3), now.AddDays(16), now));
        Assert.False(SessionReschedulePolicy.CanReschedule(
            "tutor", created, created.AddDays(3), now.AddDays(16).AddTicks(1), now));
        Assert.False(SessionReschedulePolicy.CanReschedule(
            "tutor", created, created.AddDays(3), now.AddDays(1), now.AddTicks(1)));
    }

    [Fact]
    public void TuteeCanRescheduleOnlyAfterFiveMinutesAndWithinTwentyFourHoursOfCurrentStart()
    {
        var created = DateTime.UtcNow;
        var now = created.AddMinutes(5);
        var currentStart = now.AddDays(2);

        Assert.True(SessionReschedulePolicy.CanReschedule(
            "tutee", created, currentStart, currentStart.AddHours(24), now));
        Assert.True(SessionReschedulePolicy.CanReschedule(
            "tutee", created, currentStart, currentStart.AddHours(-24), now));
        Assert.False(SessionReschedulePolicy.CanReschedule(
            "tutee", created, currentStart, currentStart.AddHours(24).AddTicks(1), now));
        Assert.False(SessionReschedulePolicy.CanReschedule(
            "tutee", created, currentStart, currentStart.AddHours(1), now.AddTicks(-1)));
    }

    [Fact]
    public void ReschedulingRequiresFutureTimeAndTutorOrTuteeRole()
    {
        var now = DateTime.UtcNow;
        var created = now.AddMinutes(-10);

        Assert.False(SessionReschedulePolicy.CanReschedule(
            "tutee", created, now.AddHours(1), now, now));
        Assert.False(SessionReschedulePolicy.CanReschedule(
            "student", created, now.AddHours(1), now.AddMinutes(30), now));
    }
}
