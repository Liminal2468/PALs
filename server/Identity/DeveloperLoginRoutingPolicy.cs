using System.Net.Mail;

namespace Palsys.Server.Identity;

public static class DeveloperLoginRoutingPolicy
{
    public static bool IsPalsAdminAddress(string? email)
    {
        if (string.IsNullOrWhiteSpace(email)) return false;
        var normalizedEmail = email.Trim();
        return MailAddress.TryCreate(normalizedEmail, out var address)
            && address.Address.Equals(normalizedEmail, StringComparison.OrdinalIgnoreCase)
            && address.Address.EndsWith("@pals.me", StringComparison.OrdinalIgnoreCase);
    }

    public static bool RequiresAdminLogin(
        string? email,
        string? palRole,
        bool isDummy)
    {
        if (IsPalsAdminAddress(email))
            return true;
        if (ValidatorDeveloperAccessPolicy.IsAllowedEmail(email))
            return true;
        return !isDummy && (palRole is "admin" or "developer");
    }
}
