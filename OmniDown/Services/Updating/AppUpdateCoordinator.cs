using System;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using Windows.ApplicationModel;
using Windows.Networking.Connectivity;
using Windows.Storage;
using Windows.System;

namespace OmniDown.Services.Updating;

public static class AppUpdateCoordinator
{
    public static Version GetCurrentVersion()
    {
        try
        {
            PackageVersion v = Package.Current.Id.Version;
            return new Version(v.Major, v.Minor, v.Build, v.Revision);
        }
        catch
        {
            return typeof(AppUpdateCoordinator).Assembly.GetName().Version ?? new Version(0, 1, 0, 0);
        }
    }

    public static string GetCurrentVersionDisplay()
    {
        Version v = GetCurrentVersion();
        return $"v{v.Major}.{v.Minor}.{v.Build}.{v.Revision}";
    }

    public static Uri GetCurrentReleasePageUri()
    {
        Version v = GetCurrentVersion();
        string tag = v.Revision == 0
            ? $"v{v.Major}.{v.Minor}.{v.Build}"
            : $"v{v.Major}.{v.Minor}.{v.Build}.{v.Revision}";
        return new Uri($"https://github.com/JordanQD/OmniDown/releases/tag/{tag}");
    }

    public static bool IsMeteredNetwork()
    {
        try
        {
            ConnectionProfile? profile = NetworkInformation.GetInternetConnectionProfile();
            ConnectionCost? cost = profile?.GetConnectionCost();
            if (cost is null)
            {
                return false;
            }

            return cost.Roaming
                || cost.ApproachingDataLimit
                || cost.OverDataLimit
                || cost.NetworkCostType is NetworkCostType.Fixed or NetworkCostType.Variable;
        }
        catch
        {
            return false;
        }
    }

    public static async Task<bool> LaunchInstallerAsync(string msixPath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(msixPath) || !File.Exists(msixPath))
            {
                return false;
            }

            StorageFile file = await StorageFile.GetFileFromPathAsync(msixPath);
            return await Launcher.LaunchFileAsync(file);
        }
        catch
        {
            return false;
        }
    }

    public static void StartBackgroundUpdateCheck(
        Microsoft.UI.Dispatching.DispatcherQueue dispatcher,
        Func<string, string> localize,
        Action<string, string, Action> showToast,
        Action openAboutSettings)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(4)).ConfigureAwait(false);
                Version currentVersion = GetCurrentVersion();
                AppUpdateService.Shared.CleanupOldInstallers(currentVersion);

                AppUpdateSnapshot result = await AppUpdateService.Shared.CheckForUpdatesAsync(
                    currentVersion,
                    isManual: false,
                    isMeteredNetwork: IsMeteredNetwork()).ConfigureAwait(false);

                AppUpdateSettings settings = AppUpdateSettingsStore.Load();
                if (!settings.ShowUpdateNotifications || result.Release is null)
                {
                    return;
                }

                if (result.State == AppUpdateState.ReadyToInstall && !string.IsNullOrWhiteSpace(result.DownloadedFilePath))
                {
                    string path = result.DownloadedFilePath;
                    string msg = string.Format(CultureInfo.CurrentCulture, localize("UpdateToastReadyMessage"), result.Release.TagName);
                    string actionLabel = localize("UpdateInstallNow");
                    dispatcher.TryEnqueue(() =>
                        showToast(msg, actionLabel, () => _ = LaunchInstallerAsync(path)));
                }
                else if (result.State == AppUpdateState.UpdateAvailable)
                {
                    string msg = string.Format(CultureInfo.CurrentCulture, localize("UpdateToastAvailableMessage"), result.Release.TagName);
                    string actionLabel = localize("UpdateViewDetails");
                    dispatcher.TryEnqueue(() =>
                        showToast(msg, actionLabel, openAboutSettings));
                }
            }
            catch
            {
            }
        });
    }
}
