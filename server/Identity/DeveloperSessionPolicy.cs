using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;

namespace Palsys.Server.Identity;

public static class DeveloperSessionPolicy
{
    public const string MfaSetupPendingClaim = "pals_mfa_setup_pending";
    public const string MfaSetupPendingValue = "true";
    public const string MfaVerifiedClaim = "pals_mfa_verified";
    public const string MfaVerifiedValue = "true";
    public const string TemporaryAccessExpiresAtClaim = "pals_temporary_access_expires_at";
    public static readonly TimeSpan MfaSetupWindow = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan TrustedSessionLifetime = TimeSpan.FromDays(5);

    public static bool RequiresMfa(string role) => role is "admin" or "developer";

    public static bool IsMfaSetupPending(ClaimsPrincipal principal) =>
        IsMfaSetupPending(principal, DateTimeOffset.UtcNow);

    public static bool IsMfaSetupPending(ClaimsPrincipal principal, DateTimeOffset now) =>
        principal.HasClaim(MfaSetupPendingClaim, MfaSetupPendingValue)
        && HasActiveTemporaryAccess(principal, now);

    public static bool IsTrustedMfaSession(ClaimsPrincipal principal) =>
        IsTrustedMfaSession(principal, DateTimeOffset.UtcNow);

    public static bool IsTrustedMfaSession(ClaimsPrincipal principal, DateTimeOffset now) =>
        DeveloperRolePolicy.IsPrivileged(principal)
        && principal.HasClaim(MfaVerifiedClaim, MfaVerifiedValue)
        && HasActiveTemporaryAccess(principal, now);

    public static bool HasActiveTemporaryAccess(ClaimsPrincipal principal, DateTimeOffset now)
    {
        var expiryClaim = principal.FindFirst(TemporaryAccessExpiresAtClaim);
        if (expiryClaim is null) return true;
        return long.TryParse(
                expiryClaim.Value,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var expiry)
            && expiry > now.ToUnixTimeSeconds();
    }

    public static IReadOnlyList<Claim> TrustedMfaClaims =>
        TrustedMfaClaimsFor(null);

    public static IReadOnlyList<Claim> TrustedMfaClaimsFor(DateTimeOffset? expiresAt) =>
        ClaimsWithOptionalExpiry(MfaVerifiedClaim, MfaVerifiedValue, expiresAt);

    public static IReadOnlyList<Claim> MfaSetupClaimsFor(DateTimeOffset? expiresAt) =>
        ClaimsWithOptionalExpiry(MfaSetupPendingClaim, MfaSetupPendingValue, expiresAt);

    public static bool AllowsMfaSetupRequest(string method, PathString path) =>
        (HttpMethods.IsGet(method)
            && (path.Equals("/dev/mfa")
                || path.Equals("/")
                || path.Equals("/index.html")
                || path.Equals("/scripts/login.js")
                || path.Equals("/styles/login.css")
                || path.Equals("/faqs.html")
                || path.Equals("/contactsupport.html")
                || path.Equals("/z/pals.png")))
        || (HttpMethods.IsPost(method)
            && (path.Equals("/dev/mfa/setup")
                || path.Equals("/dev/mfa/confirm")
                || path.Equals("/dev/logout")));

    public static AuthenticationProperties CreateMfaSetupProperties(
        DateTimeOffset now,
        DateTimeOffset? accessExpiresAt = null) =>
        new()
        {
            ExpiresUtc = Min(now.Add(MfaSetupWindow), accessExpiresAt, now),
            AllowRefresh = false,
        };

    public static AuthenticationProperties CreateTrustedSessionProperties(
        DateTimeOffset now,
        DateTimeOffset? accessExpiresAt = null) =>
        new()
        {
            IsPersistent = true,
            ExpiresUtc = Min(now.Add(TrustedSessionLifetime), accessExpiresAt, now),
            AllowRefresh = false,
        };

    private static IReadOnlyList<Claim> ClaimsWithOptionalExpiry(
        string claimType,
        string claimValue,
        DateTimeOffset? expiresAt)
    {
        if (expiresAt is null)
            return [new Claim(claimType, claimValue)];
        return
        [
            new Claim(claimType, claimValue),
            new Claim(
                TemporaryAccessExpiresAtClaim,
                expiresAt.Value.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)),
        ];
    }

    private static DateTimeOffset Min(
        DateTimeOffset proposed,
        DateTimeOffset? accessExpiresAt,
        DateTimeOffset now)
    {
        if (accessExpiresAt is null) return proposed;
        var expiry = accessExpiresAt.Value;
        if (expiry <= now)
            throw new InvalidOperationException("Temporary privileged access has expired.");
        return expiry < proposed ? expiry : proposed;
    }
}
