using Palsys.Server.Identity;

namespace Palsys.Server.Tests;

public sealed class ValidatorDeveloperAccessPolicyTests
{
    [Theory]
    [InlineData("validator.000001@cubao.sti.edu.ph")]
    [InlineData("validator.000002@cubao.sti.edu.ph")]
    [InlineData("validator.000003@cubao.sti.edu.ph")]
    [InlineData("validator.100000@cubao.sti.edu.ph")]
    [InlineData("VALIDATOR.100000@CUBAO.STI.EDU.PH")]
    public void AllowsOnlyApprovedValidatorAddresses(string email)
    {
        Assert.True(ValidatorDeveloperAccessPolicy.IsAllowedEmail(email));
    }

    [Theory]
    [InlineData("validator.200000@cubao.sti.edu.ph")]
    [InlineData("student@cubao.sti.edu.ph")]
    [InlineData("validator.100000@other.example")]
    public void RejectsUnapprovedAddresses(string email)
    {
        Assert.False(ValidatorDeveloperAccessPolicy.IsAllowedEmail(email));
    }
}
