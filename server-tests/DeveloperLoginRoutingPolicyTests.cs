using Palsys.Server.Identity;

namespace Palsys.Server.Tests;

public sealed class DeveloperLoginRoutingPolicyTests
{
    [Theory]
    [InlineData("developer@pals.me")]
    public void RoutesPalsAdminAddressToAdminLogin(string email)
    {
        Assert.True(DeveloperLoginRoutingPolicy.RequiresAdminLogin(email, null, false));
    }

    [Fact]
    public void RoutesSchoolDomainAccountsThroughNormalStudentLogin()
    {
        Assert.False(DeveloperLoginRoutingPolicy.RequiresAdminLogin(
            "student.100000@cubao.sti.edu.ph",
            "student",
            false));
    }

    [Fact]
    public void RoutesValidatorAccountsToAdminLoginBeforeTheirDeveloperRoleIsApplied()
    {
        Assert.True(DeveloperLoginRoutingPolicy.RequiresAdminLogin(
            "validator.100000@cubao.sti.edu.ph",
            "student",
            false));
    }

    [Theory]
    [InlineData("admin", false)]
    [InlineData("developer", false)]
    public void RoutesPrivilegedPalAccountsToAdminLogin(string role, bool isDummy)
    {
        Assert.True(DeveloperLoginRoutingPolicy.RequiresAdminLogin(
            "staff@cubao.sti.edu.ph",
            role,
            isDummy));
    }

    [Theory]
    [InlineData("student")]
    [InlineData("tutor")]
    [InlineData("tutee")]
    public void LeavesParticipantAccountsOnStudentLogin(string role)
    {
        Assert.False(DeveloperLoginRoutingPolicy.RequiresAdminLogin(
            "student@cubao.sti.edu.ph",
            role,
            false));
    }

    [Fact]
    public void DoesNotRouteDummyAdminAccountToAdminLogin()
    {
        Assert.False(DeveloperLoginRoutingPolicy.RequiresAdminLogin(
            "dummy.123456@cubao.sti.edu.ph",
            "admin",
            true));
    }

    [Fact]
    public void RejectsMalformedPalsAdminAddresses()
    {
        Assert.False(DeveloperLoginRoutingPolicy.IsPalsAdminAddress("bad@@pals.me"));
        Assert.False(DeveloperLoginRoutingPolicy.IsPalsAdminAddress("student@cubao.sti.edu.ph"));
    }
}
