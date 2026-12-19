namespace Palsys.Server.Data;

public sealed record AppUpdateInfo(
    string LatestVersion,
    int LatestVersionCode,
    int MinimumSupportedVersionCode,
    bool UpdateAvailable,
    bool Mandatory,
    bool DownloadAvailable,
    string Sha256,
    string ReleaseNotes);

public static class AppUpdatePolicy
{
    public static AppUpdateInfo Create(
        int currentVersionCode,
        int latestVersionCode,
        int minimumSupportedVersionCode,
        string latestVersion,
        bool downloadAvailable,
        string sha256,
        string releaseNotes)
    {
        if (latestVersionCode <= 0)
            throw new ArgumentOutOfRangeException(nameof(latestVersionCode), "The latest app version code must be positive.");
        if (minimumSupportedVersionCode <= 0)
            throw new ArgumentOutOfRangeException(nameof(minimumSupportedVersionCode), "The minimum supported app version code must be positive.");
        if (minimumSupportedVersionCode > latestVersionCode)
            throw new ArgumentException("The minimum supported app version code cannot exceed the latest version code.", nameof(minimumSupportedVersionCode));

        return new AppUpdateInfo(
            string.IsNullOrWhiteSpace(latestVersion) ? "1.0.0" : latestVersion.Trim(),
            latestVersionCode,
            minimumSupportedVersionCode,
            currentVersionCode < latestVersionCode,
            currentVersionCode < minimumSupportedVersionCode,
            downloadAvailable,
            sha256.Trim(),
            releaseNotes.Trim());
    }

    public static int ParseVersionCode(string? value, string settingName)
    {
        if (!int.TryParse(value, out var parsed) || parsed <= 0)
            throw new InvalidOperationException($"{settingName} must be a positive integer.");
        return parsed;
    }
}
