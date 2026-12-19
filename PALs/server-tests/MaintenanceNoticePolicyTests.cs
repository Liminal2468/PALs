using Palsys.Server.Data;

namespace Palsys.Server.Tests;

public sealed class MaintenanceNoticePolicyTests
{
    [Fact]
    public void AcceptsNonEmptyMessageAndFutureTimesWithPhtOffset()
    {
        var now = new DateTimeOffset(2026, 12, 15, 8, 0, 0, TimeSpan.Zero);
        var maintenanceAt = new DateTimeOffset(2026, 12, 15, 17, 0, 0, TimeSpan.FromHours(8));
        var expiresAt = new DateTimeOffset(2026, 12, 16, 17, 0, 0, TimeSpan.FromHours(8));

        Assert.Null(MaintenanceNoticePolicy.Validate(
            "The system will proceed with maintenance",
            maintenanceAt,
            expiresAt,
            now));
    }

    [Fact]
    public void RejectsMissingOrPastScheduleTimes()
    {
        var now = new DateTimeOffset(2026, 12, 15, 8, 0, 0, TimeSpan.Zero);
        var future = now.AddHours(1);

        Assert.Equal(
            "maintenance_message_required",
            MaintenanceNoticePolicy.Validate("  ", future, future, now));
        Assert.Equal(
            "maintenance_time_must_be_future",
            MaintenanceNoticePolicy.Validate("Notice", now, future, now));
        Assert.Equal(
            "maintenance_expiry_must_be_future",
            MaintenanceNoticePolicy.Validate("Notice", future, now, now));
    }

    [Fact]
    public void EnforcesTheNoticeMessageLength()
    {
        var now = DateTimeOffset.UtcNow;
        var future = now.AddHours(1);

        Assert.Equal(
            "maintenance_message_too_long",
            MaintenanceNoticePolicy.Validate(
                new string('x', MaintenanceNoticePolicy.MaximumMessageLength + 1),
                future,
                future,
                now));
    }

    [Fact]
    public void RequiresMaintenanceEndToFollowItsStart()
    {
        var now = DateTimeOffset.UtcNow;
        var maintenanceAt = now.AddHours(1);

        Assert.Equal(
            "maintenance_expiry_must_follow_start",
            MaintenanceNoticePolicy.Validate(
                "Notice",
                maintenanceAt,
                maintenanceAt,
                now));
    }
}
