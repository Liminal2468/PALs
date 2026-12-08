using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;

namespace Palsys.Server.Identity;

public static class DeveloperSessionPolicy
{
    public const string MfaSetupPendingClaim = "pals_mfa_setup_pending";
    public const string MfaSetupPendingValue = "true";
    public const string MfaVerifiedClaim = "pals_mfa_verified";
    public const string MfaVerifiedValue = "true";
    public static readonly TimeSpan MfaSetupWindow = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan TrustedSessionLifetime = TimeSpan.FromDays(5);

    public static bool RequiresMfa(string role) => role is "admin" or "developer";

    public static bool IsMfaSetupPending(ClaimsPrincipal principal) =>
        principal.HasClaim(MfaSetupPendingClaim, MfaSetupPendingValue);

    public static bool IsTrustedMfaSession(ClaimsPrincipal principal) =>
        DeveloperRolePolicy.IsPrivileged(principal)
        && principal.HasClaim(MfaVerifiedClaim, MfaVerifiedValue);

    public static IReadOnlyList<Claim> TrustedMfaClaims =>
        [new Claim(MfaVerifiedClaim, MfaVerifiedValue)];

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

    public static AuthenticationProperties CreateMfaSetupProperties(DateTimeOffset now) =>
        new()
        {
            ExpiresUtc = now.Add(MfaSetupWindow),
            AllowRefresh = false,
        };

    public static AuthenticationProperties CreateTrustedSessionProperties(DateTimeOffset now) =>
        new()
        {
            IsPersistent = true,
            ExpiresUtc = now.Add(TrustedSessionLifetime),
            AllowRefresh = false,
        };
}
