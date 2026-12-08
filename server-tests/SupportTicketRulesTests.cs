using Palsys.Server.Data;

namespace Palsys.Server.Tests;

public sealed class SupportTicketRulesTests
{
    [Theory]
    [InlineData("tutor", "tutor")]
    [InlineData("ADMIN", "admin")]
    [InlineData("developer", "developer")]
    public void EligibleActiveStaffCanBeSelected(string role, string expectedRole)
    {
        var account = Account("active", [role]);

        Assert.True(SupportTicketRules.IsEligibleStaff(account));
        Assert.Equal(expectedRole, SupportTicketRules.StaffRole(account));
    }

    [Fact]
    public void StaffRoleUsesTheHighestPrivilegeWhenAccountHasMultipleRoles()
    {
        var account = Account("active", ["tutor", "developer", "admin"]);

        Assert.Equal("admin", SupportTicketRules.StaffRole(account));
    }

    [Theory]
    [InlineData("disabled", false)]
    [InlineData("active", true)]
    public void OnlyActiveNonDummyStaffCanBeSelected(string status, bool isDummy)
    {
        var account = Account(status, ["tutor"], isDummy);

        Assert.Equal(status == "active" && !isDummy, SupportTicketRules.IsEligibleStaff(account));
    }

    [Fact]
    public void LearnerWithoutStaffRoleCannotBeSelected()
    {
        var account = Account("active", ["student"]);

        Assert.False(SupportTicketRules.IsEligibleStaff(account));
        Assert.Null(SupportTicketRules.StaffRole(account));
    }

    private static PalsAccountSummary Account(
        string status,
        IReadOnlyList<string> roles,
        bool isDummy = false) =>
        new(1, "user@example.test", "Test User", status, roles, isDummy);
}
