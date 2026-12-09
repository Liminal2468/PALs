namespace Palsys.Server.Identity;

public static class ValidatorDeveloperAccessPolicy
{
    private static readonly HashSet<string> AllowedEmails = new(StringComparer.Ordinal)
    {
        "validator.000001@cubao.sti.edu.ph",
        "validator.000002@cubao.sti.edu.ph",
        "validator.000003@cubao.sti.edu.ph",
        "validator.100000@cubao.sti.edu.ph",
    };

    public static bool IsAllowedEmail(string? email) =>
        email is not null && AllowedEmails.Contains(email.Trim().ToLowerInvariant());
}
