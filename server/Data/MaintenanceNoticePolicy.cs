namespace Palsys.Server.Data;

/// <summary>Validates learner-facing maintenance notice content and timing.</summary>
public static class MaintenanceNoticePolicy
{
    public const int MaximumMessageLength = 4000;

    /// <summary>Returns a stable error code when a message or schedule is invalid.</summary>
    public static string? Validate(
        string? message,
        DateTimeOffset? maintenanceAt,
        DateTimeOffset? expiresAt,
        DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(message))
            return "maintenance_message_required";
        if (message.Trim().Length > MaximumMessageLength)
            return "maintenance_message_too_long";
        if (maintenanceAt is null || maintenanceAt.Value <= now)
            return "maintenance_time_must_be_future";
        if (expiresAt is null || expiresAt.Value <= now)
            return "maintenance_expiry_must_be_future";
        if (expiresAt.Value <= maintenanceAt.Value)
            return "maintenance_expiry_must_follow_start";

        return null;
    }
}
