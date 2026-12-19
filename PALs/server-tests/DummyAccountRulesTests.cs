using Palsys.Server.Data;

namespace Palsys.Server.Tests;

public sealed class DummyAccountRulesTests
{
    [Theory]
    [InlineData("000000", true)]
    [InlineData("123456", true)]
    [InlineData("12345", false)]
    [InlineData("1234567", false)]
    [InlineData("12a456", false)]
    [InlineData(null, false)]
    public void IsValidIdRequiresSixAsciiDigits(string? value, bool expected) =>
        Assert.Equal(expected, DummyAccountRules.IsValidId(value));

    [Theory]
    [InlineData("dummy", "dummy", true)]
    [InlineData("Test User_1", "Test User_1", true)]
    [InlineData("A-Name", "A-Name", true)]
    [InlineData("a;b", "a;b", false)]
    [InlineData("", "", false)]
    public void TryNormalizeNameAllowsOnlySpecifiedCharacters(string value, string expected, bool expectedAccepted)
    {
        var accepted = DummyAccountRules.TryNormalizeName(value, out var name);

        Assert.Equal(expectedAccepted, accepted);
        Assert.Equal(expected, name);
    }

    [Theory]
    [InlineData("dela-cruz.654321@cubao.sti.edu.ph", true)]
    [InlineData("dela_cruz.654321@cubao.sti.edu.ph", true)]
    [InlineData("dummy.000001@cubao.sti.edu.ph", true)]
    [InlineData("dummy.000002@cubao.sti.edu.ph", true)]
    [InlineData("dummy.000123@cubao.sti.edu.ph", true)]
    [InlineData("dela.cruz.654321@cubao.sti.edu.ph", false)]
    [InlineData("reighlyt05@gmail.com", false)]
    public void IsSchoolEmailSupportsCompoundSurnames(string email, bool expected)
    {
        Assert.Equal(expected, DummyAccountRules.IsSchoolEmail(email));
    }

    [Theory]
    [InlineData("dummy.000123@cubao.sti.edu.ph", true)]
    [InlineData("dummy.12345@cubao.sti.edu.ph", false)]
    [InlineData("dummy.1234567@cubao.sti.edu.ph", false)]
    public void IsDummyEmailRequiresSixDigitId(string email, bool expected)
    {
        Assert.Equal(expected, DummyAccountRules.IsDummyEmail(email));
    }

    [Fact]
    public void TryNormalizeNameAcceptsThirtyButRejectsThirtyOneCharacters()
    {
        Assert.True(DummyAccountRules.TryNormalizeName(new string('x', 30), out _));
        Assert.False(DummyAccountRules.TryNormalizeName(new string('x', 31), out _));
    }

    [Fact]
    public void RolesAreNormalizedAndRestrictedToAllowlist()
    {
        Assert.True(DummyAccountRules.TryNormalizeRoles(["Tutor", "tutor"], out var roles));
        Assert.Equal(["tutor"], roles);
        Assert.False(DummyAccountRules.TryNormalizeRoles(["developer"], out _));
    }

    [Theory]
    [InlineData("santos.123456@cubao.sti.edu.ph", "Santos", "02000123456")]
    [InlineData("dela-cruz.654321@cubao.sti.edu.ph", "Dela-Cruz", "02000654321")]
    [InlineData("dela_cruz.654321@cubao.sti.edu.ph", "Dela_Cruz", "02000654321")]
    public void StudentIdentityUsesSurnameAndSchoolId(string email, string expectedName, string expectedId)
    {
        Assert.Equal(expectedName, DummyAccountRules.DisplayNameFromEmail(email));
        Assert.Equal(expectedId, DummyAccountRules.SchoolIdFromEmail(email));
    }

    [Fact]
    public void DummyEmailPreservesLeadingZeroes()
    {
        Assert.Equal("dummy.000007@cubao.sti.edu.ph", DummyAccountRules.EmailFromId("000007"));
    }

    [Theory]
    [InlineData("000001")]
    [InlineData("000002")]
    public void DummyAccountsOneAndTwoRemainRecognized(string id)
    {
        var email = DummyAccountRules.EmailFromId(id);

        Assert.True(DummyAccountRules.IsSchoolEmail(email));
        Assert.True(DummyAccountRules.IsDummyEmail(email));
    }
}
