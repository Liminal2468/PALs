namespace Palsys.Server.Data;

public static class DeveloperParticipantRolePolicy
{
    public static bool TryGetRoles(string? roleMode, out string[] roles)
    {
        roles = roleMode?.Trim().ToLowerInvariant() switch
        {
            "tutor" => ["tutor"],
            "tutee" => ["tutee"],
            "hybrid" => ["tutor", "tutee"],
            _ => [],
        };
        return roles.Length > 0;
    }

    public static string GetRoleMode(IReadOnlyCollection<string> roles)
    {
        var hasTutor = roles.Contains("tutor", StringComparer.Ordinal);
        var hasTutee = roles.Contains("tutee", StringComparer.Ordinal);
        return (hasTutor, hasTutee) switch
        {
            (true, true) => "hybrid",
            (true, false) => "tutor",
            (false, true) => "tutee",
            _ => "hybrid",
        };
    }
}
