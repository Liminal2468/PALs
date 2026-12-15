using Microsoft.AspNetCore.Mvc;
using Palsys.Server.Data;

namespace Palsys.Server.Controllers;

[ApiController]
[Route("api/app")]
public sealed class AppUpdateController(IConfiguration configuration) : ControllerBase
{
    [HttpGet("updates")]
    public IActionResult Updates(
        [FromQuery] int currentVersionCode = 0,
        [FromQuery] bool download = false,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var latestVersionCode = AppUpdatePolicy.ParseVersionCode(
            configuration["APP_UPDATE_VERSION_CODE"] ?? "1",
            "APP_UPDATE_VERSION_CODE");
        var minimumSupportedVersionCode = AppUpdatePolicy.ParseVersionCode(
            configuration["APP_UPDATE_MIN_VERSION_CODE"] ?? "1",
            "APP_UPDATE_MIN_VERSION_CODE");
        var latestVersion = configuration["APP_UPDATE_VERSION"]?.Trim() ?? "1.0.0";
        var sha256 = configuration["APP_UPDATE_SHA256"]?.Trim() ?? "";
        var releaseNotes = configuration["APP_UPDATE_RELEASE_NOTES"]?.Trim() ?? "";
        var apkPath = configuration["APP_UPDATE_APK_PATH"]?.Trim();
        var downloadAvailable = !string.IsNullOrWhiteSpace(apkPath)
            && !string.IsNullOrWhiteSpace(sha256)
            && System.IO.File.Exists(apkPath);

        var info = AppUpdatePolicy.Create(
            currentVersionCode,
            latestVersionCode,
            minimumSupportedVersionCode,
            latestVersion,
            downloadAvailable,
            sha256,
            releaseNotes);

        if (download)
        {
            if (!downloadAvailable)
                return NotFound(new
                {
                    error = new
                    {
                        code = "app_update_package_unavailable",
                        message = "The latest Android package is not available.",
                    },
                });
            if (!info.UpdateAvailable)
                return NotFound(new
                {
                    error = new
                    {
                        code = "app_update_not_required",
                        message = "The requested app version is already current.",
                    },
                });

            var stream = new FileStream(
                apkPath!,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 64 * 1024,
                useAsync: true);
            return File(
                stream,
                "application/vnd.android.package-archive",
                "pals-sti.apk",
                enableRangeProcessing: true);
        }

        return Ok(new AppUpdateResponse(
            info.LatestVersion,
            info.LatestVersionCode,
            info.MinimumSupportedVersionCode,
            info.UpdateAvailable,
            info.Mandatory,
            info.DownloadAvailable,
            "/api/app/updates?download=true",
            info.Sha256,
            info.ReleaseNotes));
    }
}

/// <summary>Describes the latest Android application package available from the host.</summary>
public sealed record AppUpdateResponse(
    string LatestVersion,
    int LatestVersionCode,
    int MinimumSupportedVersionCode,
    bool UpdateAvailable,
    bool Mandatory,
    bool DownloadAvailable,
    string DownloadUrl,
    string Sha256,
    string ReleaseNotes);
