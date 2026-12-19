using System.Globalization;

namespace Palsys.Server.Data;

/// <summary>Builds the tutor-authored chat message posted when a tutor claims a learner request.</summary>
public static class TutorClaimMessageFormatter
{
    private static readonly TimeSpan PhilippineOffset = TimeSpan.FromHours(8);

    // pre-message scope
    /// <summary>Formats the accepted request and proposed session start in Philippine time.</summary>
    public static string Format(string subject, DateTime scheduledStartUtc, DateTime nowUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);

        var startPht = new DateTimeOffset(
            DateTime.SpecifyKind(scheduledStartUtc, DateTimeKind.Utc)).ToOffset(PhilippineOffset);
        var nowPht = new DateTimeOffset(
            DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc)).ToOffset(PhilippineOffset);
        var startTime = startPht.ToString("h:mm tt", CultureInfo.InvariantCulture);
        var availability = startPht.Date == nowPht.Date
            ? $"today at {startTime}"
            : $"later on {startPht.ToString("dd-MM-yyyy", CultureInfo.InvariantCulture)} at {startTime}";

        return $"I have accepted your request for {subject} and I am available {availability} (PHT).";
    }
}
