using Palsys.Server.Data;

namespace Palsys.Server.Tests;

public sealed class AppUpdatePolicyTests
{
    [Fact]
    public void Create_marks_newer_and_mandatory_updates()
    {
        var info = AppUpdatePolicy.Create(
            currentVersionCode: 1,
            latestVersionCode: 3,
            minimumSupportedVersionCode: 2,
            latestVersion: "3.0.0",
            downloadAvailable: true,
            sha256: "abc",
            releaseNotes: "New learning tools");

        Assert.True(info.UpdateAvailable);
        Assert.True(info.Mandatory);
        Assert.True(info.DownloadAvailable);
        Assert.Equal("3.0.0", info.LatestVersion);
    }

    [Fact]
    public void Create_marks_current_app_as_up_to_date()
    {
        var info = AppUpdatePolicy.Create(
            currentVersionCode: 3,
            latestVersionCode: 3,
            minimumSupportedVersionCode: 2,
            latestVersion: "3.0.0",
            downloadAvailable: true,
            sha256: "",
            releaseNotes: "");

        Assert.False(info.UpdateAvailable);
        Assert.False(info.Mandatory);
    }

    [Fact]
    public void ParseVersionCode_rejects_invalid_configuration()
    {
        var exception = Assert.Throws<InvalidOperationException>(
            () => AppUpdatePolicy.ParseVersionCode("not-a-number", "APP_UPDATE_VERSION_CODE"));

        Assert.Contains("APP_UPDATE_VERSION_CODE", exception.Message);
    }
}
