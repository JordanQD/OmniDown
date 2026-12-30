using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OmniDown.Services.Localization;
using OmniDown.Services.Updating;
using System;
using System.Globalization;
using Windows.System;

namespace OmniDown.Controls;

public sealed partial class AboutSettingsSectionControl : UserControl
{
    private const string MicrosoftStoreProductUri = "ms-windows-store://pdp/?productid=9P07KH2R325B";
    private bool _syncingUpdatePreferences;

    public AboutSettingsSectionControl()
    {
        InitializeComponent();
#if OMNIDOWN_STORE_BUILD
        UpdateExpander.Visibility = Visibility.Collapsed;
        StoreUpdateCard.Visibility = Visibility.Visible;
        ApplyStoreUpdateLabels();
#else
        ApplyUpdateStaticLabels();
#endif
        Loaded += AboutSettingsSectionControl_Loaded;
        Unloaded += AboutSettingsSectionControl_Unloaded;
    }

    internal SettingSearchEntry[] SearchEntries =>
    [
#if OMNIDOWN_STORE_BUILD
        new(StoreUpdateCard, "update", "upgrade", "store", "release", "notes", "version", "更新", "升级", "商店", "版本", "发行说明"),
#else
        new(UpdateExpander, "update", "upgrade", "release", "notes", "version", "更新", "升级", "版本", "发行说明"),
#endif
        new(AboutAppCard, "about", "version", "omnidown", "关于", "版本"),
        new(AboutCloneCard, "clone", "repository", "github", "克隆", "仓库"),
        new(AboutIssueCard, "bug", "issue", "feature", "github", "问题", "建议"),
        new(AboutReferencesCard, "dependencies", "references", "license", "files", "motrix", "aria2", "unigetui", "winui", "依赖", "参考", "许可证"),
        new(AboutTrackerSourcesCard, "tracker", "trackers", "trackerslist", "TrackersListCollection", "ngosang", "xiu2", "bittorrent", "追踪器", "服务器"),
        new(AboutLicenseCard, "license", "third-party", "notice", "warranty", "mit", "gpl", "许可证", "第三方", "声明")
    ];

    internal StackPanel AboutSettingsContentControl => AboutSettingsContent;
    internal TextBlock AboutVersionTextControl => AboutVersionText;
    internal TextBlock AboutCloneCommandTextControl => AboutCloneCommandText;

    internal event RoutedEventHandler? CopyCloneCommandRequested;
    internal event RoutedEventHandler? OpenAboutLinkRequested;

    private void AboutSettingsSectionControl_Loaded(object sender, RoutedEventArgs e)
    {
#if OMNIDOWN_STORE_BUILD
        UpdateExpander.Visibility = Visibility.Collapsed;
        StoreUpdateCard.Visibility = Visibility.Visible;
        ApplyStoreUpdateLabels();
#else
        AppUpdateService.Shared.StateChanged -= UpdateService_StateChanged;
        AppUpdateService.Shared.StateChanged += UpdateService_StateChanged;

        ApplyUpdateStaticLabels();
        SyncUpdatePreferences(AppUpdateSettingsStore.Load());
        SyncUpdateUi(AppUpdateService.Shared.Current);
#endif
    }

    private void AboutSettingsSectionControl_Unloaded(object sender, RoutedEventArgs e)
    {
        AppUpdateService.Shared.StateChanged -= UpdateService_StateChanged;
    }

    private void UpdateService_StateChanged(object? sender, AppUpdateSnapshot snapshot)
    {
        Microsoft.UI.Dispatching.DispatcherQueue? dispatcher = DispatcherQueue;
        dispatcher?.TryEnqueue(() => SyncUpdateUi(snapshot));
    }

    private void ApplyStoreUpdateLabels()
    {
        StoreUpdateCard.Header = AppUpdateCoordinator.GetCurrentVersionDisplay();
        StoreReleaseNotesLink.Content = Strings.Get("UpdateReleaseNotes");
        StoreReleaseNotesLink.NavigateUri = AppUpdateCoordinator.GetCurrentReleasePageUri();
        StoreCheckUpdatesButton.Content = Strings.Get("UpdateCheckButton");
    }

    private async void StoreCheckUpdatesButton_Click(object sender, RoutedEventArgs e)
    {
        await Launcher.LaunchUriAsync(new Uri(MicrosoftStoreProductUri));
    }

    private void ApplyUpdateStaticLabels()
    {
        UpdateExpander.Header = AppUpdateCoordinator.GetCurrentVersionDisplay();
        ReleaseNotesLink.Content = Strings.Get("UpdateReleaseNotes");
        AutoDownloadUpdatesTitle.Text = Strings.Get("UpdateAutoDownloadTitle");
        AutoDownloadUpdatesSubtitle.Text = Strings.Get("UpdateAutoDownloadSubtitle");
        ShowUpdateNotificationsCheck.Content = Strings.Get("UpdateShowNotifications");
    }

    private void SyncUpdatePreferences(AppUpdateSettings settings)
    {
        _syncingUpdatePreferences = true;
        try
        {
            AutoDownloadUpdatesCheck.IsChecked = settings.AutoDownloadUpdates;
            ShowUpdateNotificationsCheck.IsChecked = settings.ShowUpdateNotifications;
        }
        finally
        {
            _syncingUpdatePreferences = false;
        }
    }

    private void SyncUpdateUi(AppUpdateSnapshot snapshot)
    {
        bool hasNewerRelease = snapshot.State is AppUpdateState.UpdateAvailable
            or AppUpdateState.Downloading
            or AppUpdateState.ReadyToInstall;
        if (hasNewerRelease
            && !string.IsNullOrWhiteSpace(snapshot.Release?.ReleasePageUrl)
            && Uri.TryCreate(snapshot.Release.ReleasePageUrl, UriKind.Absolute, out Uri? releaseUri))
        {
            ReleaseNotesLink.NavigateUri = releaseUri;
        }
        else
        {
            ReleaseNotesLink.NavigateUri = AppUpdateCoordinator.GetCurrentReleasePageUri();
        }

        switch (snapshot.State)
        {
            case AppUpdateState.Checking:
                CheckUpdatesButton.Content = Strings.Get("UpdateChecking");
                CheckUpdatesButton.IsEnabled = false;
                UpdateStatusText.Visibility = Visibility.Collapsed;
                break;

            case AppUpdateState.UpToDate:
                CheckUpdatesButton.Content = Strings.Get("UpdateCheckButton");
                CheckUpdatesButton.IsEnabled = true;
                UpdateStatusText.Text = Strings.Get("UpdateUpToDate");
                UpdateStatusText.Visibility = Visibility.Visible;
                break;

            case AppUpdateState.UpdateAvailable:
                CheckUpdatesButton.Content = Strings.Get("UpdateDownloadButton");
                CheckUpdatesButton.IsEnabled = true;
                UpdateStatusText.Text = string.Format(
                    CultureInfo.CurrentCulture,
                    Strings.Get("UpdateAvailableStatus"),
                    snapshot.Release?.TagName ?? string.Empty);
                UpdateStatusText.Visibility = Visibility.Visible;
                break;

            case AppUpdateState.Downloading:
                CheckUpdatesButton.Content = string.Format(
                    CultureInfo.CurrentCulture,
                    Strings.Get("UpdateDownloadingProgress"),
                    (int)Math.Round(snapshot.DownloadProgress));
                CheckUpdatesButton.IsEnabled = true;
                UpdateStatusText.Text = Strings.Get("UpdateClickToCancel");
                UpdateStatusText.Visibility = Visibility.Visible;
                break;

            case AppUpdateState.ReadyToInstall:
                CheckUpdatesButton.Content = Strings.Get("UpdateInstallNow");
                CheckUpdatesButton.IsEnabled = true;
                UpdateStatusText.Text = string.Format(
                    CultureInfo.CurrentCulture,
                    Strings.Get("UpdateReadyStatus"),
                    snapshot.Release?.TagName ?? string.Empty);
                UpdateStatusText.Visibility = Visibility.Visible;
                break;

            case AppUpdateState.Error:
                CheckUpdatesButton.Content = Strings.Get("UpdateCheckButton");
                CheckUpdatesButton.IsEnabled = true;
                UpdateStatusText.Text = Strings.Get("UpdateCheckFailed");
                UpdateStatusText.Visibility = Visibility.Visible;
                break;

            default:
                CheckUpdatesButton.Content = Strings.Get("UpdateCheckButton");
                CheckUpdatesButton.IsEnabled = true;
                UpdateStatusText.Visibility = Visibility.Collapsed;
                break;
        }
    }

    private async void CheckUpdatesButton_Click(object sender, RoutedEventArgs e)
    {
        AppUpdateSnapshot snapshot = AppUpdateService.Shared.Current;
        switch (snapshot.State)
        {
            case AppUpdateState.Downloading:
                AppUpdateService.Shared.CancelDownload();
                return;

            case AppUpdateState.ReadyToInstall when !string.IsNullOrWhiteSpace(snapshot.DownloadedFilePath):
                bool launched = await AppUpdateCoordinator.LaunchInstallerAsync(snapshot.DownloadedFilePath);
                if (!launched && !string.IsNullOrWhiteSpace(snapshot.Release?.ReleasePageUrl))
                {
                    await Launcher.LaunchUriAsync(new Uri(snapshot.Release.ReleasePageUrl));
                }
                return;

            case AppUpdateState.UpdateAvailable:
                await AppUpdateService.Shared.DownloadUpdateAsync(AppUpdateCoordinator.GetCurrentVersion());
                return;

            default:
                await AppUpdateService.Shared.CheckForUpdatesAsync(
                    AppUpdateCoordinator.GetCurrentVersion(),
                    isManual: true,
                    isMeteredNetwork: AppUpdateCoordinator.IsMeteredNetwork());
                return;
        }
    }

    private void UpdatePreference_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncingUpdatePreferences)
        {
            return;
        }

        AppUpdateSettings current = AppUpdateSettingsStore.Load();
        AppUpdateSettings updated = current with
        {
            AutoDownloadUpdates = AutoDownloadUpdatesCheck.IsChecked == true,
            ShowUpdateNotifications = ShowUpdateNotificationsCheck.IsChecked == true,
        };
        AppUpdateSettingsStore.Save(updated);
    }

    private void CopyCloneCommandButton_Click(object sender, RoutedEventArgs args)
    {
        CopyCloneCommandRequested?.Invoke(sender, args);
    }

    private void OpenAboutLinkButton_Click(object sender, RoutedEventArgs args)
    {
        OpenAboutLinkRequested?.Invoke(sender, args);
    }
}
