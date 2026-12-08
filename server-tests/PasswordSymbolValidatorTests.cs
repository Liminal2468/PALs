using Microsoft.AspNetCore.Identity;
using Palsys.Server.Identity;

namespace Palsys.Server.Tests;

public sealed class PasswordSymbolValidatorTests
{
    [Theory]
    [InlineData("Abcd1234!")]
    [InlineData("Abcd1234€")]
    public async Task AcceptsPasswordWithPunctuationOrSymbol(string password)
    {
        var result = await new PasswordSymbolValidator()
            .ValidateAsync(null!, new PalIdentityUser(), password);

        Assert.True(result.Succeeded);
    }

    [Theory]
    [InlineData("Abcd1234 ")]
    [InlineData("Abcd1234")]
    public async Task RejectsPasswordWithoutPunctuationOrSymbol(string password)
    {
        var result = await new PasswordSymbolValidator()
            .ValidateAsync(null!, new PalIdentityUser(), password);

        Assert.False(result.Succeeded);
        Assert.Contains(result.Errors, error => error.Code == "PasswordRequiresSymbol");
    }
}
