using System.Text;
using Palsys.Server.Identity;

namespace Palsys.Server.Tests;

public sealed class AuthenticatorQrCodeTests
{
    [Fact]
    public void CreatesAnSvgDataUriForTheAuthenticatorSetupUri()
    {
        const string otpauthUri = "otpauth://totp/PALs%3Adeveloper%40pals.me?secret=JBSWY3DPEHPK3PXP&issuer=PALs&digits=6&period=30";

        var dataUri = AuthenticatorQrCode.CreateDataUri(otpauthUri);

        Assert.StartsWith("data:image/svg+xml;base64,", dataUri);
        var svg = Encoding.UTF8.GetString(Convert.FromBase64String(dataUri["data:image/svg+xml;base64,".Length..]));
        Assert.Contains("<svg", svg);
        Assert.DoesNotContain("JBSWY3DPEHPK3PXP", svg);
    }
}
