using Palsys.Server.Data;

namespace Palsys.Server.Tests;

public sealed class DeveloperParticipantRolePolicyTests
{
    [Theory]
    [InlineData("tutor", "tutor")]
    [InlineData("TUTEE", "tutee")]
    [InlineData("hybrid", "hybrid")]
    public void TryGetRolesAcceptsOnlyParticipantModes(string mode, string expectedMode)
    {
        Assert.True(DeveloperParticipantRolePolicy.TryGetRoles(mode, out var roles));
        Assert.Equal(expectedMode, DeveloperParticipantRolePolicy.GetRoleMode(roles));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("student")]
    [InlineData("admin")]
    public void TryGetRolesRejectsUnlistedModes(string? mode)
    {
        Assert.False(DeveloperParticipantRolePolicy.TryGetRoles(mode, out var roles));
        Assert.Empty(roles);
    }

    [Fact]
    public void MissingSavedParticipantRolesDefaultToHybrid()
    {
        Assert.Equal("hybrid", DeveloperParticipantRolePolicy.GetRoleMode([]));
    }
}
