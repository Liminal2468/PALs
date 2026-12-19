using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;

namespace Palsys.Server.Identity;

public sealed record DeveloperCredential(
    string Email,
    string Role,
    PalIdentityUser User,
    DateTimeOffset? TemporaryAccessExpiresAt = null)
{
    public bool TwoFactorEnabled => User.TwoFactorEnabled;
}

public sealed record RegisteredDeveloperAccount(string Email, IReadOnlyList<string> Roles, bool HasPassword);

public static class DeveloperRolePolicy
{
    public static bool IsPrivileged(ClaimsPrincipal principal) =>
        principal.Identity?.IsAuthenticated == true
        && (principal.IsInRole("admin") || principal.IsInRole("developer"));
}

public sealed class DeveloperIdentityStore
{
    private static readonly string[] AllowedRoles = ["developer", "admin", "tutor", "tutee"];
    private readonly UserManager<PalIdentityUser> users;
    private readonly RoleManager<PalIdentityRole> roles;
    private readonly MfaReplayStore mfaReplay;
    private readonly ValidatorDeveloperAccessStore validatorDeveloperAccess;
    private readonly string connectionString;

    public DeveloperIdentityStore(
        UserManager<PalIdentityUser> users,
        RoleManager<PalIdentityRole> roles,
        MfaReplayStore mfaReplay,
        ValidatorDeveloperAccessStore validatorDeveloperAccess,
        IConfiguration configuration)
    {
        this.users = users;
        this.roles = roles;
        this.mfaReplay = mfaReplay;
        this.validatorDeveloperAccess = validatorDeveloperAccess;
        connectionString = IdentityConnection.Build(configuration);
    }

    public async Task<DeveloperCredential?> AuthenticateAsync(string email, string password, CancellationToken cancellationToken)
    {
        var credential = await FindEligibleAsync(email, cancellationToken);
        if (credential is null || string.IsNullOrEmpty(password)) return null;
        if (!await users.CheckPasswordAsync(credential.User, password))
        {
            if (credential.User.LockoutEnabled)
                await users.AccessFailedAsync(credential.User);
            return null;
        }

        await users.ResetAccessFailedCountAsync(credential.User);
        return credential;
    }

    public async Task<DeveloperCredential?> FindEligibleAsync(string email, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(email)) return null;
        var user = await users.FindByEmailAsync(email.Trim());
        if (user is null || !await users.IsEmailConfirmedAsync(user)) return null;
        if (await users.IsLockedOutAsync(user)) return null;

        var normalizedEmail = user.Email ?? email.Trim().ToLowerInvariant();
        var isValidator = ValidatorDeveloperAccessPolicy.IsAllowedEmail(normalizedEmail);
        var userRoles = await users.GetRolesAsync(user);
        var role = isValidator
            ? userRoles.FirstOrDefault(value => value == "developer")
            : userRoles.FirstOrDefault(value => AllowedRoles.Contains(value, StringComparer.Ordinal));
        if (role is null || !await IsPalAccountActiveAsync(user.PalUserId, cancellationToken)) return null;
        if (!await roles.RoleExistsAsync(role)) return null;

        DateTimeOffset? temporaryAccessExpiresAt = null;
        if (isValidator)
        {
            if (user.PalUserId is not long palUserId) return null;
            temporaryAccessExpiresAt = await validatorDeveloperAccess.GetActiveAccessExpiresAtAsync(
                normalizedEmail,
                user.Id,
                palUserId,
                cancellationToken);
            if (temporaryAccessExpiresAt is null) return null;
        }

        return new DeveloperCredential(normalizedEmail, role, user, temporaryAccessExpiresAt);
    }

    public async Task<IReadOnlyList<RegisteredDeveloperAccount>> ListPrivilegedAccountsAsync()
    {
        var developerUsers = await users.GetUsersInRoleAsync("developer");
        var adminUsers = await users.GetUsersInRoleAsync("admin");
        var accounts = developerUsers.Concat(adminUsers).DistinctBy(user => user.Id);
        var result = new List<RegisteredDeveloperAccount>();
        foreach (var user in accounts)
        {
            if (string.IsNullOrWhiteSpace(user.Email)) continue;
            var roles = (await users.GetRolesAsync(user))
                .Where(role => role is "admin" or "developer")
                .OrderBy(role => role, StringComparer.Ordinal)
                .ToArray();
            result.Add(new RegisteredDeveloperAccount(user.Email, roles, !string.IsNullOrEmpty(user.PasswordHash)));
        }

        return result.OrderBy(account => account.Email, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public async Task<PalIdentityUser?> FindAsync(string email) => await users.FindByEmailAsync(email.Trim());

    public async Task<bool> HasStudentPasswordAsync(long palUserId, CancellationToken cancellationToken)
    {
        var user = await users.Users.SingleOrDefaultAsync(account => account.PalUserId == palUserId);
        return user is not null
            && !await HasPrivilegedRoleAsync(user)
            && await users.HasPasswordAsync(user);
    }

    public async Task<IdentityResult> SetStudentPasswordAsync(long palUserId, string email, string password)
    {
        var normalizedEmail = email.Trim().ToLowerInvariant();
        var user = await users.FindByEmailAsync(normalizedEmail);
        if (user is not null)
        {
            if ((user.PalUserId is not null && user.PalUserId != palUserId)
                || await HasPrivilegedRoleAsync(user)
                || await users.HasPasswordAsync(user))
            {
                return IdentityResult.Failed(new IdentityError
                {
                    Code = "password_already_configured",
                    Description = "A password cannot be set for this account.",
                });
            }

            user.PalUserId = palUserId;
            user.EmailConfirmed = true;
            user.LockoutEnabled = true;
            var linked = await users.UpdateAsync(user);
            if (!linked.Succeeded) return linked;
            return await users.AddPasswordAsync(user, password);
        }

        var created = new PalIdentityUser
        {
            UserName = normalizedEmail,
            Email = normalizedEmail,
            EmailConfirmed = true,
            LockoutEnabled = true,
            PalUserId = palUserId,
        };
        return await users.CreateAsync(created, password);
    }

    public async Task<IdentityResult> ChangeStudentPasswordAsync(
        long palUserId,
        string email,
        string currentPassword,
        string newPassword,
        CancellationToken cancellationToken)
    {
        var user = await users.Users.SingleOrDefaultAsync(account => account.PalUserId == palUserId);
        if (user is null
            || !string.Equals(user.Email, email, StringComparison.OrdinalIgnoreCase)
            || !await users.HasPasswordAsync(user))
        {
            return IdentityResult.Failed(new IdentityError
            {
                Code = "password_account_unavailable",
                Description = "A PALs password is not configured for this account.",
            });
        }

        if (await HasPrivilegedRoleAsync(user))
        {
            return IdentityResult.Failed(new IdentityError
            {
                Code = "password_account_unavailable",
                Description = "A PALs learner password is not configured for this account.",
            });
        }

        return await users.ChangePasswordAsync(user, currentPassword, newPassword);
    }

    public async Task<PalIdentityUser?> AuthenticateStudentAsync(
        long palUserId,
        string email,
        string password,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(password)) return null;
        var user = await users.FindByEmailAsync(email.Trim());
        if (user is null
            || user.PalUserId != palUserId
            || !await users.IsEmailConfirmedAsync(user)
            || await users.IsLockedOutAsync(user)
            || await HasPrivilegedRoleAsync(user))
        {
            return null;
        }

        if (!await users.CheckPasswordAsync(user, password))
        {
            if (user.LockoutEnabled)
                await users.AccessFailedAsync(user);
            return null;
        }

        await users.ResetAccessFailedCountAsync(user);
        return user;
    }

    public bool RequiresMfa(DeveloperCredential credential) =>
        DeveloperSessionPolicy.RequiresMfa(credential.Role);

    public async Task<bool> VerifyAuthenticatorCodeAsync(
        PalIdentityUser user,
        string? code,
        CancellationToken cancellationToken,
        bool requireEnabled = true)
    {
        var normalized = NormalizeCode(code);
        if (normalized is null || (requireEnabled && !user.TwoFactorEnabled)) return false;
        if (!await users.VerifyTwoFactorTokenAsync(
                user,
                TokenOptions.DefaultAuthenticatorProvider,
                normalized))
            return false;

        return await mfaReplay.TryConsumeAsync(user.Id, normalized, cancellationToken);
    }

    public static string? NormalizeCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        var normalized = code.Replace(" ", "", StringComparison.Ordinal).Trim();
        return normalized.Length is >= 6 and <= 8 && normalized.All(char.IsDigit)
            ? normalized
            : null;
    }

    private async Task<bool> IsPalAccountActiveAsync(long? palUserId, CancellationToken cancellationToken)
    {
        if (palUserId is null || string.IsNullOrWhiteSpace(connectionString)) return false;
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT account_status FROM users WHERE id = @id LIMIT 1";
        command.Parameters.AddWithValue("@id", palUserId.Value);
        var status = await command.ExecuteScalarAsync(cancellationToken);
        return status is string value && value.Equals("active", StringComparison.OrdinalIgnoreCase);
    }

    private async Task<bool> HasPrivilegedRoleAsync(PalIdentityUser user)
    {
        var userRoles = await users.GetRolesAsync(user);
        return userRoles.Contains("admin", StringComparer.Ordinal)
            || userRoles.Contains("developer", StringComparer.Ordinal);
    }

}
