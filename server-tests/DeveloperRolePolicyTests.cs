using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Palsys.Server.Identity;

namespace Palsys.Server.Tests;

public sealed class DeveloperRolePolicyTests
{
    [Theory]
    [InlineData("admin")]
    [InlineData("developer")]
    public void AllowsPrivilegedRoles(string role)
    {
        var principal = Principal("identity-cookie", role);

        Assert.True(DeveloperRolePolicy.IsPrivileged(principal));
    }

    [Theory]
    [InlineData("tutor")]
    [InlineData("tutee")]
    public void RejectsParticipantRoles(string role)
    {
        var principal = Principal("identity-cookie", role);

        Assert.False(DeveloperRolePolicy.IsPrivileged(principal));
    }

    [Fact]
    public void AllowsPrivilegedRoleWhenPrincipalHasMultipleRoles()
    {
        var principal = Principal("identity-cookie", "tutor", "developer");

        Assert.True(DeveloperRolePolicy.IsPrivileged(principal));
    }

    [Fact]
    public void RejectsUnauthenticatedPrincipalEvenWithPrivilegedRole()
    {
        var principal = Principal(null, "admin");

        Assert.False(DeveloperRolePolicy.IsPrivileged(principal));
    }

    [Theory]
    [InlineData("admin")]
    [InlineData("developer")]
    public void RequiresMfaForEveryPrivilegedRole(string role)
    {
        Assert.True(DeveloperSessionPolicy.RequiresMfa(role));
    }

    [Fact]
    public void TrustedMfaSessionRequiresPrivilegedRoleAndVerifiedClaim()
    {
        var claims = new[]
        {
            new Claim(ClaimTypes.Role, "admin"),
            new Claim(DeveloperSessionPolicy.MfaVerifiedClaim, DeveloperSessionPolicy.MfaVerifiedValue),
        };
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            claims,
            "identity-cookie",
            ClaimTypes.Name,
            ClaimTypes.Role));

        Assert.True(DeveloperSessionPolicy.IsTrustedMfaSession(principal));
        Assert.False(DeveloperSessionPolicy.IsTrustedMfaSession(Principal("identity-cookie", "admin")));
    }

    [Theory]
    [InlineData("student")]
    [InlineData("tutor")]
    [InlineData("tutee")]
    public void DoesNotRequirePrivilegedMfaForLearnerRoles(string role)
    {
        Assert.False(DeveloperSessionPolicy.RequiresMfa(role));
    }

    [Fact]
    public void TrustedSessionExpiresAfterFiveDaysWithoutRefresh()
    {
        var now = DateTimeOffset.UtcNow;
        var properties = DeveloperSessionPolicy.CreateTrustedSessionProperties(now);

        Assert.True(properties.IsPersistent);
        Assert.False(properties.AllowRefresh);
        Assert.Equal(now.AddDays(5).ToUnixTimeSeconds(), properties.ExpiresUtc?.ToUnixTimeSeconds());
    }

    [Fact]
    public void MfaSetupSessionExpiresAfterFifteenMinutes()
    {
        var now = DateTimeOffset.UtcNow;
        var properties = DeveloperSessionPolicy.CreateMfaSetupProperties(now);

        Assert.False(properties.IsPersistent);
        Assert.False(properties.AllowRefresh);
        Assert.Equal(now.AddMinutes(15).ToUnixTimeSeconds(), properties.ExpiresUtc?.ToUnixTimeSeconds());
    }

    [Fact]
    public void TemporaryDeveloperSessionExpiresAtItsGrantCutoff()
    {
        var now = DateTimeOffset.Parse("2026-12-17T15:59:59Z");
        var expiresAt = DateTimeOffset.Parse("2026-12-17T16:00:00Z");
        var claims = new[]
            {
                new Claim(ClaimTypes.Role, "developer"),
            }
            .Concat(DeveloperSessionPolicy.TrustedMfaClaimsFor(expiresAt));
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            claims,
            "identity-cookie",
            ClaimTypes.Name,
            ClaimTypes.Role));

        Assert.True(DeveloperSessionPolicy.IsTrustedMfaSession(principal, now));
        Assert.False(DeveloperSessionPolicy.IsTrustedMfaSession(principal, expiresAt));
        Assert.Equal(
            expiresAt,
            DeveloperSessionPolicy.CreateTrustedSessionProperties(now, expiresAt).ExpiresUtc);
    }

    [Fact]
    public void TemporaryMfaSetupCannotContinueAfterGrantCutoff()
    {
        var expiresAt = DateTimeOffset.Parse("2026-12-17T16:00:00Z");
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            DeveloperSessionPolicy.MfaSetupClaimsFor(expiresAt),
            "identity-cookie",
            ClaimTypes.Name,
            ClaimTypes.Role));

        Assert.True(DeveloperSessionPolicy.IsMfaSetupPending(principal, expiresAt.AddSeconds(-1)));
        Assert.False(DeveloperSessionPolicy.IsMfaSetupPending(principal, expiresAt));
        Assert.Equal(
            expiresAt,
            DeveloperSessionPolicy.CreateMfaSetupProperties(expiresAt.AddMinutes(-5), expiresAt).ExpiresUtc);
    }

    [Theory]
    [InlineData("GET", "/dev/mfa", true)]
    [InlineData("GET", "/index.html", true)]
    [InlineData("GET", "/scripts/login.js", true)]
    [InlineData("POST", "/dev/mfa/setup", true)]
    [InlineData("POST", "/dev/mfa/confirm", true)]
    [InlineData("POST", "/dev/logout", true)]
    [InlineData("GET", "/dev/session", false)]
    [InlineData("GET", "/pals.html", false)]
    [InlineData("POST", "/dev/mfa/disable", false)]
    public void LimitsSetupOnlySessionToEnrollmentEndpoints(string method, string path, bool allowed)
    {
        Assert.Equal(allowed, DeveloperSessionPolicy.AllowsMfaSetupRequest(method, new PathString(path)));
    }

    private static ClaimsPrincipal Principal(string? authenticationType, params string[] roles)
    {
        var claims = roles.Select(role => new Claim(ClaimTypes.Role, role));
        return new ClaimsPrincipal(new ClaimsIdentity(
            claims,
            authenticationType,
            ClaimTypes.Name,
            ClaimTypes.Role));
    }
}
