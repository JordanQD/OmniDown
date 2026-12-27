using System;

namespace OmniDown.Services.Updating;

public enum AppUpdateState
{
    Idle,
    Checking,
    UpToDate,
    UpdateAvailable,
    Downloading,
    ReadyToInstall,
    Error,
}

public sealed record AppReleaseInfo(
    Version Version,
    string TagName,
    string ReleasePageUrl,
    string AssetName,
    string DownloadUrl,
    long AssetSize,
    string ReleaseNotes);

public sealed record AppUpdateSnapshot(
    AppUpdateState State,
    AppReleaseInfo? Release = null,
    double DownloadProgress = 0,
    string? DownloadedFilePath = null,
    string? ErrorMessage = null);
