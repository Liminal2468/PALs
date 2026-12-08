namespace Palsys.Server.Data;

public static class SessionReschedulePolicy
{
    private static readonly TimeSpan TutorEditWindow = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan TuteeScheduleWindow = TimeSpan.FromHours(24);
    private static readonly TimeSpan TutorScheduleHorizon = TimeSpan.FromDays(16);

    public static bool CanReschedule(
        string participantRole,
        DateTime requestCreatedAtUtc,
        DateTime currentStartUtc,
        DateTime requestedStartUtc,
        DateTime nowUtc)
    {
        if (requestedStartUtc <= nowUtc) return false;

        var elapsed = nowUtc - requestCreatedAtUtc;
        if (participantRole == "tutor")
        {
            return elapsed >= TimeSpan.Zero
                && elapsed <= TutorEditWindow
                && requestedStartUtc <= nowUtc + TutorScheduleHorizon;
        }

        if (participantRole == "tutee")
        {
            var change = requestedStartUtc - currentStartUtc;
            return elapsed >= TutorEditWindow
                && change >= -TuteeScheduleWindow
                && change <= TuteeScheduleWindow;
        }

        return false;
    }
}
