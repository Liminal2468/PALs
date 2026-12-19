using System.Text.RegularExpressions;

namespace Palsys.Server.Data;

// TODO: Remove As soon as development phase ends
// Dummy-account rules are defined here; authentication is wired through Controllers/DataController.cs.
public static partial class DummyAccountRules
{
    private static readonly string[] AllowedRoles = ["student", "tutor", "tutee", "admin"];

    public static bool IsSchoolEmail(string? email) =>
        email is not null && SchoolEmailRegex().IsMatch(email);

    public static bool HasDummyPrefix(string? email) =>
        email is not null
        && email.StartsWith("dummy.", StringComparison.OrdinalIgnoreCase);

    public static bool IsDummyEmail(string? email) =>
        email is not null && DummyEmailRegex().IsMatch(email);

    public static bool IsValidId(string? value) =>
        value is { Length: 6 } && value.All(char.IsAsciiDigit);

    public static bool TryNormalizeName(string? value, out string name)
    {
        name = value?.Trim() ?? "";
        return name.Length is > 0 and <= 30
            && name.All(character =>
                char.IsAsciiLetterOrDigit(character)
                || character is ' ' or '-' or '_');
    }

    public static bool TryNormalizeRoles(IEnumerable<string> roles, out string[] normalized)
    {
        var values = roles
            .Select(role => role.Trim().ToLowerInvariant())
            .ToArray();
        normalized = values.Distinct(StringComparer.Ordinal).ToArray();
        return values.Length > 0
            && values.All(role => AllowedRoles.Contains(role, StringComparer.Ordinal));
    }

    public static string DisplayNameFromEmail(string email)
    {
        var localPart = email[..email.IndexOf('@')];
        var surname = localPart.Split('.', 2)[0].ToLowerInvariant();
        return SurnamePartRegex().Replace(surname, match =>
            char.ToUpperInvariant(match.Value[0]) + match.Value[1..]);
    }

    public static string? SchoolIdFromEmail(string email)
    {
        var match = SchoolIdRegex().Match(email);
        return match.Success ? $"02000{match.Groups[1].Value}" : null;
    }

    public static string EmailFromId(string id) => $"dummy.{id}@cubao.sti.edu.ph";

    [GeneratedRegex("[a-z]+", RegexOptions.CultureInvariant)]
    private static partial Regex SurnamePartRegex();

    [GeneratedRegex(@"^[a-z]+(?:[-_][a-z]+)*\.([0-9]{6})@cubao\.sti\.edu\.ph$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SchoolIdRegex();

    [GeneratedRegex(@"^[a-z]+(?:[-_][a-z]+)*\.[0-9]{6,}@cubao\.sti\.edu\.ph$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SchoolEmailRegex();

    [GeneratedRegex(@"^dummy\.[0-9]{6}@cubao\.sti\.edu\.ph$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DummyEmailRegex();
}
