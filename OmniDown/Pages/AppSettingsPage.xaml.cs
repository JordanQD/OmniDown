using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;
using OmniDown.Controls;
using OmniDown.Services.Localization;
using OmniDown.Services.Settings;
using OmniDown.ViewModels;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading.Tasks;

namespace OmniDown.Pages;

public sealed partial class AppSettingsPage : Page
{
    private string _currentSection = string.Empty;
    private ISettingsHostActions? _hostActions;
    private Page? _activePage;
    private bool _isDisposed;

    private readonly ObservableCollection<string> _breadcrumbItems = [];

    public event EventHandler? NavigationStateChanged;
    internal event EventHandler<string>? SectionLeaving;
    internal event EventHandler<string>? SectionCreated;
    internal Func<Task<bool>>? ConfirmLeaveSectionAsync { get; set; }
    internal event RoutedEventHandler? OpenSettingsJsonRequested;
    internal event RoutedEventHandler? SaveSettingsRequested;
    internal event RoutedEventHandler? DiscardSettingsRequested;

    // ── Section events (forwarded dynamically from whichever section page is currently active) ──

    internal event EventHandler<GeneralSettingChangedEventArgs>? GeneralSettingChanged;
    internal event EventHandler<CloseBehaviorSettingChangedEventArgs>? CloseBehaviorSettingChanged;
    internal event RoutedEventHandler? BrowseDownloadDirectoryRequested;
    internal event RoutedEventHandler? DownloadSettingChanged;
    internal event RoutedEventHandler? BitTorrentSettingChanged;
    internal event RoutedEventHandler? SyncBtTrackerRequested;
    internal event RoutedEventHandler? Ed2kSettingChanged;
    internal event RoutedEventHandler? SyncEd2kRequested;
    internal event RoutedEventHandler? RandomEd2kPortRequested;
    internal event RoutedEventHandler? RandomEd2kUdpPortRequested;
    internal event RoutedEventHandler? SearchEd2kRequested;
    internal event EventHandler<Ed2kSearchDownloadRequestedEventArgs>? DownloadEd2kSearchResultRequested;
    internal event RoutedEventHandler? NetworkSettingChanged;
    internal event RoutedEventHandler? DetectSystemProxyRequested;
    internal event RoutedEventHandler? RandomBtPortRequested;
    internal event RoutedEventHandler? RandomDhtPortRequested;
    internal event RoutedEventHandler? UserAgentPresetRequested;
    internal event RoutedEventHandler? AdvancedSettingChanged;
    internal event RoutedEventHandler? BrowseAriaPathRequested;
    internal event RoutedEventHandler? CopyRpcSecretRequested;
    internal event RoutedEventHandler? GenerateRpcSecretRequested;
    internal event RoutedEventHandler? CopyExtensionApiSecretRequested;
    internal event RoutedEventHandler? GenerateExtensionApiSecretRequested;
    internal event RoutedEventHandler? OpenConfigFolderRequested;
    internal event RoutedEventHandler? OpenLogFolderRequested;
    internal event RoutedEventHandler? ClearSessionRequested;
    internal event RoutedEventHandler? StartStopAriaRequested;
    internal event RoutedEventHandler? RestartAriaRequested;
    internal event RoutedEventHandler? ManualUpdateRequested;
    internal event RoutedEventHandler? CopyCloneCommandRequested;
    internal event RoutedEventHandler? OpenAboutLinkRequested;

    public AppSettingsPage()
    {
        InitializeComponent();
        SettingsBreadcrumb.ItemsSource = _breadcrumbItems;
        SettingsFrame.Navigated += SettingsFrame_Navigated;
    }

    internal void InitializeNavigation(SettingsPageViewModel viewModel, ISettingsHostActions hostActions)
    {
        _hostActions = hostActions;
    }

    internal bool IsSectionLoaded(string section) => section switch
    {
        "Home" or "" => _activePage is SettingsHomePage,
        "General" => _activePage is GeneralSettingsPage,
        "Download" => _activePage is DownloadSettingsPage,
        "BitTorrent" => _activePage is BitTorrentSettingsPage,
        "Ed2k" => _activePage is Ed2kSettingsPage,
        "Network" => _activePage is NetworkSettingsPage,
        "Advanced" => _activePage is AdvancedSettingsPage,
        "About" => _activePage is AboutSettingsPage,
        _ => false
    };

    // ── Navigation ──

    internal void NavigateTo(string tag)
    {
        if (_isDisposed)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(tag) || tag == "Home")
        {
            NavigateToHome(new SuppressNavigationTransitionInfo());
            return;
        }

        NavigateToSection(tag);
    }

    private void NavigateToHome(NavigationTransitionInfo transitionInfo)
    {
        if (string.IsNullOrEmpty(_currentSection) && _activePage is SettingsHomePage)
        {
            ResetCurrentScrollViewerToTop();
            NavigationStateChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        string previousSection = _currentSection;
        if (!string.IsNullOrEmpty(previousSection))
        {
            SectionLeaving?.Invoke(this, previousSection);
        }

        ReleaseActivePage();

        var homePage = new SettingsHomePage();
        homePage.SectionRequested += OnSectionRequested;
        _activePage = homePage;
        _currentSection = string.Empty;
        UpdateBreadcrumb();
        ShowPage(homePage, transitionInfo);
        SectionCreated?.Invoke(this, "Home");

        NavigationStateChanged?.Invoke(this, EventArgs.Empty);
        ScheduleDeferredCollection();
    }

    private void OnSectionRequested(object? sender, string tag)
    {
        if (string.IsNullOrWhiteSpace(tag) || tag == _currentSection)
        {
            return;
        }

        _ = NavigateToSectionWithConfirmAsync(tag);
    }

    private async Task NavigateToSectionWithConfirmAsync(string tag)
    {
        if (!string.IsNullOrEmpty(_currentSection) && ConfirmLeaveSectionAsync is not null)
        {
            if (!await ConfirmLeaveSectionAsync())
            {
                return;
            }
        }

        NavigateToSection(tag);
    }

    private void NavigateToSection(string tag)
    {
        if (tag == _currentSection && IsSectionLoaded(tag))
        {
            ResetCurrentScrollViewerToTop();
            NavigationStateChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        Page? newPage = CreateSectionPage(tag);
        if (newPage is null)
        {
            return;
        }

        string previousSection = _currentSection;
        if (!string.IsNullOrEmpty(previousSection))
        {
            SectionLeaving?.Invoke(this, previousSection);
        }

        ReleaseActivePage();

        AttachSectionPage(newPage);
        _activePage = newPage;
        _currentSection = tag;
        UpdateBreadcrumb();

        SectionCreated?.Invoke(this, tag);
        ShowPage(newPage, new SlideNavigationTransitionInfo
        {
            Effect = SlideNavigationTransitionEffect.FromRight
        });

        NavigationStateChanged?.Invoke(this, EventArgs.Empty);
        ScheduleDeferredCollection();
    }

    private Page? CreateSectionPage(string tag) => tag switch
    {
        "General" => new GeneralSettingsPage { HostActions = _hostActions },
        "Download" => new DownloadSettingsPage { HostActions = _hostActions },
        "BitTorrent" => new BitTorrentSettingsPage { HostActions = _hostActions },
        "Ed2k" => new Ed2kSettingsPage { HostActions = _hostActions },
        "Network" => new NetworkSettingsPage { HostActions = _hostActions },
        "Advanced" => new AdvancedSettingsPage { HostActions = _hostActions },
        "About" => new AboutSettingsPage { HostActions = _hostActions },
        _ => null
    };

    private void AttachSectionPage(Page page)
    {
        switch (page)
        {
            case GeneralSettingsPage general:
                general.GeneralSettingChanged += OnGeneralSettingChanged;
                general.CloseBehaviorSettingChanged += OnCloseBehaviorSettingChanged;
                break;
            case DownloadSettingsPage download:
                download.BrowseDownloadDirectoryRequested += OnBrowseDownloadDirectoryRequested;
                download.DownloadSettingChanged += OnDownloadSettingChanged;
                break;
            case BitTorrentSettingsPage bt:
                bt.BitTorrentSettingChanged += OnBitTorrentSettingChanged;
                bt.SyncBtTrackerRequested += OnSyncBtTrackerRequested;
                break;
            case Ed2kSettingsPage ed2k:
                ed2k.Ed2kSettingChanged += OnEd2kSettingChanged;
                ed2k.SyncEd2kRequested += OnSyncEd2kRequested;
                ed2k.RandomEd2kPortRequested += OnRandomEd2kPortRequested;
                ed2k.RandomEd2kUdpPortRequested += OnRandomEd2kUdpPortRequested;
                ed2k.SearchEd2kRequested += OnSearchEd2kRequested;
                ed2k.DownloadEd2kSearchResultRequested += OnDownloadEd2kSearchResultRequested;
                break;
            case NetworkSettingsPage network:
                network.NetworkSettingChanged += OnNetworkSettingChanged;
                network.DetectSystemProxyRequested += OnDetectSystemProxyRequested;
                network.RandomBtPortRequested += OnRandomBtPortRequested;
                network.RandomDhtPortRequested += OnRandomDhtPortRequested;
                network.UserAgentPresetRequested += OnUserAgentPresetRequested;
                break;
            case AdvancedSettingsPage advanced:
                advanced.AdvancedSettingChanged += OnAdvancedSettingChanged;
                advanced.BrowseAriaPathRequested += OnBrowseAriaPathRequested;
                advanced.CopyRpcSecretRequested += OnCopyRpcSecretRequested;
                advanced.GenerateRpcSecretRequested += OnGenerateRpcSecretRequested;
                advanced.CopyExtensionApiSecretRequested += OnCopyExtensionApiSecretRequested;
                advanced.GenerateExtensionApiSecretRequested += OnGenerateExtensionApiSecretRequested;
                advanced.OpenConfigFolderRequested += OnOpenConfigFolderRequested;
                advanced.OpenLogFolderRequested += OnOpenLogFolderRequested;
                advanced.ClearSessionRequested += OnClearSessionRequested;
                advanced.StartStopAriaRequested += OnStartStopAriaRequested;
                advanced.RestartAriaRequested += OnRestartAriaRequested;
                advanced.ManualUpdateRequested += OnManualUpdateRequested;
                break;
            case AboutSettingsPage about:
                about.CopyCloneCommandRequested += OnCopyCloneCommandRequested;
                about.OpenAboutLinkRequested += OnOpenAboutLinkRequested;
                break;
        }
    }

    private void ReleaseActivePage()
    {
        Page? previous = _activePage;
        _activePage = null;
        if (previous is null)
        {
            return;
        }

        switch (previous)
        {
            case SettingsHomePage home:
                home.SectionRequested -= OnSectionRequested;
                break;
            case GeneralSettingsPage general:
                general.GeneralSettingChanged -= OnGeneralSettingChanged;
                general.CloseBehaviorSettingChanged -= OnCloseBehaviorSettingChanged;
                general.HostActions = null;
                break;
            case DownloadSettingsPage download:
                download.BrowseDownloadDirectoryRequested -= OnBrowseDownloadDirectoryRequested;
                download.DownloadSettingChanged -= OnDownloadSettingChanged;
                download.HostActions = null;
                break;
            case BitTorrentSettingsPage bt:
                bt.BitTorrentSettingChanged -= OnBitTorrentSettingChanged;
                bt.SyncBtTrackerRequested -= OnSyncBtTrackerRequested;
                bt.HostActions = null;
                break;
            case Ed2kSettingsPage ed2k:
                ed2k.Ed2kSettingChanged -= OnEd2kSettingChanged;
                ed2k.SyncEd2kRequested -= OnSyncEd2kRequested;
                ed2k.RandomEd2kPortRequested -= OnRandomEd2kPortRequested;
                ed2k.RandomEd2kUdpPortRequested -= OnRandomEd2kUdpPortRequested;
                ed2k.SearchEd2kRequested -= OnSearchEd2kRequested;
                ed2k.DownloadEd2kSearchResultRequested -= OnDownloadEd2kSearchResultRequested;
                ed2k.HostActions = null;
                break;
            case NetworkSettingsPage network:
                network.NetworkSettingChanged -= OnNetworkSettingChanged;
                network.DetectSystemProxyRequested -= OnDetectSystemProxyRequested;
                network.RandomBtPortRequested -= OnRandomBtPortRequested;
                network.RandomDhtPortRequested -= OnRandomDhtPortRequested;
                network.UserAgentPresetRequested -= OnUserAgentPresetRequested;
                network.HostActions = null;
                break;
            case AdvancedSettingsPage advanced:
                advanced.AdvancedSettingChanged -= OnAdvancedSettingChanged;
                advanced.BrowseAriaPathRequested -= OnBrowseAriaPathRequested;
                advanced.CopyRpcSecretRequested -= OnCopyRpcSecretRequested;
                advanced.GenerateRpcSecretRequested -= OnGenerateRpcSecretRequested;
                advanced.CopyExtensionApiSecretRequested -= OnCopyExtensionApiSecretRequested;
                advanced.GenerateExtensionApiSecretRequested -= OnGenerateExtensionApiSecretRequested;
                advanced.OpenConfigFolderRequested -= OnOpenConfigFolderRequested;
                advanced.OpenLogFolderRequested -= OnOpenLogFolderRequested;
                advanced.ClearSessionRequested -= OnClearSessionRequested;
                advanced.StartStopAriaRequested -= OnStartStopAriaRequested;
                advanced.RestartAriaRequested -= OnRestartAriaRequested;
                advanced.ManualUpdateRequested -= OnManualUpdateRequested;
                advanced.HostActions = null;
                break;
            case AboutSettingsPage about:
                about.CopyCloneCommandRequested -= OnCopyCloneCommandRequested;
                about.OpenAboutLinkRequested -= OnOpenAboutLinkRequested;
                about.HostActions = null;
                break;
        }
    }

    internal void DisposeAndDetach()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        SettingsFrame.Navigated -= SettingsFrame_Navigated;
        ReleaseActivePage();
        SettingsFrame.Content = null;
        SettingsContentScrollViewerControl = null;
        SettingsBreadcrumb.ItemsSource = null;
        _breadcrumbItems.Clear();
        _hostActions = null;
    }

    private static void ScheduleDeferredCollection()
    {
        _ = Task.Run(async () =>
        {
            await Task.Delay(350);
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false);
        });
    }

    // ── Event forwarding handlers ──

    private void OnGeneralSettingChanged(object? sender, GeneralSettingChangedEventArgs e) => GeneralSettingChanged?.Invoke(sender, e);
    private void OnCloseBehaviorSettingChanged(object? sender, CloseBehaviorSettingChangedEventArgs e) => CloseBehaviorSettingChanged?.Invoke(sender, e);
    private void OnBrowseDownloadDirectoryRequested(object sender, RoutedEventArgs e) => BrowseDownloadDirectoryRequested?.Invoke(sender, e);
    private void OnDownloadSettingChanged(object sender, RoutedEventArgs e) => DownloadSettingChanged?.Invoke(sender, e);
    private void OnBitTorrentSettingChanged(object sender, RoutedEventArgs e) => BitTorrentSettingChanged?.Invoke(sender, e);
    private void OnSyncBtTrackerRequested(object sender, RoutedEventArgs e) => SyncBtTrackerRequested?.Invoke(sender, e);
    private void OnEd2kSettingChanged(object sender, RoutedEventArgs e) => Ed2kSettingChanged?.Invoke(sender, e);
    private void OnSyncEd2kRequested(object sender, RoutedEventArgs e) => SyncEd2kRequested?.Invoke(sender, e);
    private void OnRandomEd2kPortRequested(object sender, RoutedEventArgs e) => RandomEd2kPortRequested?.Invoke(sender, e);
    private void OnRandomEd2kUdpPortRequested(object sender, RoutedEventArgs e) => RandomEd2kUdpPortRequested?.Invoke(sender, e);
    private void OnSearchEd2kRequested(object sender, RoutedEventArgs e) => SearchEd2kRequested?.Invoke(sender, e);
    private void OnDownloadEd2kSearchResultRequested(object? sender, Ed2kSearchDownloadRequestedEventArgs e) => DownloadEd2kSearchResultRequested?.Invoke(sender, e);
    private void OnNetworkSettingChanged(object sender, RoutedEventArgs e) => NetworkSettingChanged?.Invoke(sender, e);
    private void OnDetectSystemProxyRequested(object sender, RoutedEventArgs e) => DetectSystemProxyRequested?.Invoke(sender, e);
    private void OnRandomBtPortRequested(object sender, RoutedEventArgs e) => RandomBtPortRequested?.Invoke(sender, e);
    private void OnRandomDhtPortRequested(object sender, RoutedEventArgs e) => RandomDhtPortRequested?.Invoke(sender, e);
    private void OnUserAgentPresetRequested(object sender, RoutedEventArgs e) => UserAgentPresetRequested?.Invoke(sender, e);
    private void OnAdvancedSettingChanged(object sender, RoutedEventArgs e) => AdvancedSettingChanged?.Invoke(sender, e);
    private void OnBrowseAriaPathRequested(object sender, RoutedEventArgs e) => BrowseAriaPathRequested?.Invoke(sender, e);
    private void OnCopyRpcSecretRequested(object sender, RoutedEventArgs e) => CopyRpcSecretRequested?.Invoke(sender, e);
    private void OnGenerateRpcSecretRequested(object sender, RoutedEventArgs e) => GenerateRpcSecretRequested?.Invoke(sender, e);
    private void OnCopyExtensionApiSecretRequested(object sender, RoutedEventArgs e) => CopyExtensionApiSecretRequested?.Invoke(sender, e);
    private void OnGenerateExtensionApiSecretRequested(object sender, RoutedEventArgs e) => GenerateExtensionApiSecretRequested?.Invoke(sender, e);
    private void OnOpenConfigFolderRequested(object sender, RoutedEventArgs e) => OpenConfigFolderRequested?.Invoke(sender, e);
    private void OnOpenLogFolderRequested(object sender, RoutedEventArgs e) => OpenLogFolderRequested?.Invoke(sender, e);
    private void OnClearSessionRequested(object sender, RoutedEventArgs e) => ClearSessionRequested?.Invoke(sender, e);
    private void OnStartStopAriaRequested(object sender, RoutedEventArgs e) => StartStopAriaRequested?.Invoke(sender, e);
    private void OnRestartAriaRequested(object sender, RoutedEventArgs e) => RestartAriaRequested?.Invoke(sender, e);
    private void OnManualUpdateRequested(object sender, RoutedEventArgs e) => ManualUpdateRequested?.Invoke(sender, e);
    private void OnCopyCloneCommandRequested(object sender, RoutedEventArgs e) => CopyCloneCommandRequested?.Invoke(sender, e);
    private void OnOpenAboutLinkRequested(object sender, RoutedEventArgs e) => OpenAboutLinkRequested?.Invoke(sender, e);

    private void UpdateBreadcrumb()
    {
        _breadcrumbItems.Clear();
        _breadcrumbItems.Add(Strings.Get("SettingsHomeTitle.Text"));
        if (!string.IsNullOrEmpty(_currentSection))
        {
            _breadcrumbItems.Add(GetSectionDisplayName(_currentSection));
        }
    }

    private static string GetSectionDisplayName(string section) => section switch
    {
        "General" => Strings.Get("GeneralSettingsTitle.Text"),
        "Download" => Strings.Get("DownloadSettingsHomeCard.Header"),
        "BitTorrent" => Strings.Get("BitTorrentSettingsTitle.Text"),
        "Ed2k" => Strings.Get("Ed2kSettingsTitle.Text"),
        "Network" => Strings.Get("NetworkSettingsTitle.Text"),
        "Advanced" => Strings.Get("AdvancedSettingsTitle.Text"),
        "About" => Strings.Get("AboutSettingsHeaderText.Text"),
        _ => section
    };

    internal string? GetCurrentSettingsJsonFileName() => _currentSection switch
    {
        "General" => "general-settings.json",
        "Download" => "download-settings.json",
        "BitTorrent" => "bittorrent-settings.json",
        "Ed2k" => "ed2k-settings.json",
        "Network" => "network-settings.json",
        "Advanced" => "advanced-settings.json",
        _ => null
    };

    internal void UpdateFooterSaveState(bool hasPendingChanges, bool requiresRestart)
    {
        SaveSettingsButton.IsEnabled = hasPendingChanges;
        DiscardSettingsButton.IsEnabled = hasPendingChanges;
        SaveSettingsButton.Style = hasPendingChanges
            ? Application.Current.Resources["AccentButtonStyle"] as Style
            : Application.Current.Resources["DefaultButtonStyle"] as Style;
        SaveSettingsButton.Content = Strings.Get(requiresRestart
            ? "SettingsSaveRestartTeachingTipActionButtonContent"
            : "SettingsFooterSaveButton.Content");
    }

    private void SettingsBreadcrumb_ItemClicked(BreadcrumbBar sender, BreadcrumbBarItemClickedEventArgs args)
    {
        if (args.Index == 0 && CanGoBack)
        {
            _ = GoBackAsync();
        }
    }

    private void OpenSettingsJsonButton_Click(object sender, RoutedEventArgs e) =>
        OpenSettingsJsonRequested?.Invoke(this, e);

    private void SaveSettingsButton_Click(object sender, RoutedEventArgs e) =>
        SaveSettingsRequested?.Invoke(this, e);

    private void DiscardSettingsButton_Click(object sender, RoutedEventArgs e) =>
        DiscardSettingsRequested?.Invoke(this, e);

    internal void GoBack()
    {
        _ = GoBackAsync();
    }

    internal async Task GoBackAsync()
    {
        if (string.IsNullOrWhiteSpace(_currentSection)) return;

        if (ConfirmLeaveSectionAsync is not null && !await ConfirmLeaveSectionAsync())
        {
            return;
        }

        NavigateToHome(new SlideNavigationTransitionInfo
        {
            Effect = SlideNavigationTransitionEffect.FromLeft
        });
    }

    internal bool CanGoBack => !string.IsNullOrWhiteSpace(_currentSection);
    internal string CurrentSection => _currentSection;

    private void ShowPage(Page page, NavigationTransitionInfo transitionInfo)
    {
        SettingsFrame.Navigate(typeof(SettingsNavigationHostPage), page, transitionInfo);
    }

    private void SettingsFrame_Navigated(object sender, NavigationEventArgs e)
    {
        SettingsContentScrollViewerControl = SettingsFrame.Content is DependencyObject content
            ? FindFirstDescendant<ScrollViewer>(content)
            : null;
        ResetCurrentScrollViewerToTop();
    }

    private void ResetCurrentScrollViewerToTop()
    {
        ScrollViewer? scrollViewer = SettingsContentScrollViewerControl;
        if (scrollViewer is null) return;

        scrollViewer.ChangeView(null, 0.0, null, disableAnimation: true);
        _ = scrollViewer.DispatcherQueue.TryEnqueue(() =>
        {
            scrollViewer.UpdateLayout();
            scrollViewer.ChangeView(null, 0.0, null, disableAnimation: true);
        });
    }

    // ── Section control accessors (valid while the corresponding section is active) ──

    internal GeneralSettingsSectionControl GeneralSettingsContentControl => ((GeneralSettingsPage)_activePage!).SectionContentControl!;
    internal DownloadSettingsSectionControl DownloadSettingsContentControl => ((DownloadSettingsPage)_activePage!).SectionContentControl!;
    internal BitTorrentSettingsSectionControl BitTorrentSettingsContentControl => ((BitTorrentSettingsPage)_activePage!).SectionContentControl!;
    internal Ed2kSettingsSectionControl Ed2kSettingsContentControl => ((Ed2kSettingsPage)_activePage!).SectionContentControl!;
    internal NetworkSettingsSectionControl NetworkSettingsContentControl => ((NetworkSettingsPage)_activePage!).SectionContentControl!;
    internal AdvancedSettingsSectionControl AdvancedSettingsContentControl => ((AdvancedSettingsPage)_activePage!).SectionContentControl!;
    internal AboutSettingsSectionControl AboutSettingsContentControl => ((AboutSettingsPage)_activePage!).SectionContentControl!;

    // ── Download section individual controls (needed by MainWindow) ──

    internal TextBox DownloadDirectoryTextBoxControl => DownloadSettingsContentControl.DownloadDirectoryTextBoxControl;
    internal NumberBox MaxConcurrentDownloadsNumberBoxControl => DownloadSettingsContentControl.MaxConcurrentDownloadsNumberBoxControl;
    internal NumberBox SplitCountNumberBoxControl => DownloadSettingsContentControl.SplitCountNumberBoxControl;
    internal NumberBox MaxConnectionPerServerNumberBoxControl => DownloadSettingsContentControl.MaxConnectionPerServerNumberBoxControl;
    internal ToggleSwitch ContinueDownloadToggleSwitchControl => DownloadSettingsContentControl.ContinueDownloadToggleSwitchControl;
    internal TextBlock ContinueDownloadStateTextControl => DownloadSettingsContentControl.ContinueDownloadStateTextControl;
    internal ComboBox RemoteTimeComboBoxControl => DownloadSettingsContentControl.RemoteTimeComboBoxControl;
    internal NumberBox MaxTriesNumberBoxControl => DownloadSettingsContentControl.MaxTriesNumberBoxControl;
    internal NumberBox RetryWaitNumberBoxControl => DownloadSettingsContentControl.RetryWaitNumberBoxControl;
    internal ToggleSwitch AutoDeleteStaleRecordsToggleSwitchControl => DownloadSettingsContentControl.AutoDeleteStaleRecordsToggleSwitchControl;
    internal TextBlock AutoDeleteStaleRecordsStateTextControl => DownloadSettingsContentControl.AutoDeleteStaleRecordsStateTextControl;
    internal ToggleSwitch DeleteTorrentAfterCompleteToggleSwitchControl => DownloadSettingsContentControl.DeleteTorrentAfterCompleteToggleSwitchControl;
    internal TextBlock DeleteTorrentAfterCompleteStateTextControl => DownloadSettingsContentControl.DeleteTorrentAfterCompleteStateTextControl;

    // ── BitTorrent individual controls ──

    internal ToggleSwitch BtAutoDownloadToggleSwitchControl => BitTorrentSettingsContentControl.BtAutoDownloadToggleSwitchControl;
    internal TextBlock BtAutoDownloadStateTextControl => BitTorrentSettingsContentControl.BtAutoDownloadStateTextControl;
    internal ToggleSwitch BtForceEncryptionToggleSwitchControl => BitTorrentSettingsContentControl.BtForceEncryptionToggleSwitchControl;
    internal TextBlock BtForceEncryptionStateTextControl => BitTorrentSettingsContentControl.BtForceEncryptionStateTextControl;
    internal ComboBox BtSeedingModeComboBoxControl => BitTorrentSettingsContentControl.BtSeedingModeComboBoxControl;
    internal NumberBox BtSeedRatioNumberBoxControl => BitTorrentSettingsContentControl.BtSeedRatioNumberBoxControl;
    internal NumberBox BtSeedTimeNumberBoxControl => BitTorrentSettingsContentControl.BtSeedTimeNumberBoxControl;
    internal NumberBox BtMaxPeersNumberBoxControl => BitTorrentSettingsContentControl.BtMaxPeersNumberBoxControl;
    internal Button BtSyncTrackerButtonControl => BitTorrentSettingsContentControl.BtSyncTrackerButtonControl;
    internal ToggleSwitch BtAutoSyncTrackerToggleSwitchControl => BitTorrentSettingsContentControl.BtAutoSyncTrackerToggleSwitchControl;
    internal TextBlock BtAutoSyncTrackerStateTextControl => BitTorrentSettingsContentControl.BtAutoSyncTrackerStateTextControl;
    internal TextBlock BtLastTrackerSyncTextControl => BitTorrentSettingsContentControl.BtLastTrackerSyncTextControl;

    // ── Network individual controls ──

    internal ToggleSwitch UseSystemProxyCheckBoxControl => NetworkSettingsContentControl.UseSystemProxyCheckBoxControl;
    internal TextBlock UseSystemProxyStateTextControl => NetworkSettingsContentControl.UseSystemProxyStateTextControl;
    internal ToggleSwitch CustomProxyToggleSwitchControl => NetworkSettingsContentControl.CustomProxyToggleSwitchControl;
    internal TextBlock CustomProxyStateTextControl => NetworkSettingsContentControl.CustomProxyStateTextControl;
    internal TextBox ProxyServerTextBoxControl => NetworkSettingsContentControl.ProxyServerTextBoxControl;
    internal TextBox ProxyUsernameTextBoxControl => NetworkSettingsContentControl.ProxyUsernameTextBoxControl;
    internal PasswordBox ProxyPasswordBoxControl => NetworkSettingsContentControl.ProxyPasswordBoxControl;
    internal Button DetectSystemProxyButtonControl => NetworkSettingsContentControl.DetectSystemProxyButtonControl;
    internal TextBox ProxyBypassTextBoxControl => NetworkSettingsContentControl.ProxyBypassTextBoxControl;
    internal Button ProxyScopeDropDownButtonControl => NetworkSettingsContentControl.ProxyScopeDropDownButtonControl;
    internal CheckBox ProxyDownloadsCheckBoxControl => NetworkSettingsContentControl.ProxyDownloadsCheckBoxControl;
    internal CheckBox ProxyTrackersCheckBoxControl => NetworkSettingsContentControl.ProxyTrackersCheckBoxControl;
    internal ToggleSwitch EnableUpnpToggleSwitchControl => NetworkSettingsContentControl.EnableUpnpToggleSwitchControl;
    internal TextBlock EnableUpnpStateTextControl => NetworkSettingsContentControl.EnableUpnpStateTextControl;
    internal NumberBox BtListenPortNumberBoxControl => NetworkSettingsContentControl.BtListenPortNumberBoxControl;
    internal NumberBox DhtListenPortNumberBoxControl => NetworkSettingsContentControl.DhtListenPortNumberBoxControl;
    internal ComboBox UserAgentComboBoxControl => NetworkSettingsContentControl.UserAgentComboBoxControl;
    internal CommunityToolkit.WinUI.Controls.SettingsCard UserAgentCustomSettingCardControl => NetworkSettingsContentControl.UserAgentCustomSettingCardControl;
    internal TextBox UserAgentTextBoxControl => NetworkSettingsContentControl.UserAgentTextBoxControl;
    internal NumberBox ConnectTimeoutNumberBoxControl => NetworkSettingsContentControl.ConnectTimeoutNumberBoxControl;
    internal NumberBox TimeoutNumberBoxControl => NetworkSettingsContentControl.TimeoutNumberBoxControl;
    internal ComboBox FileAllocationComboBoxControl => NetworkSettingsContentControl.FileAllocationComboBoxControl;

    // ── Advanced individual controls ──

    internal ComboBox EngineTypeComboBoxControl => AdvancedSettingsContentControl.EngineTypeComboBoxControl;
    internal TextBlock EngineVersionTextControl => AdvancedSettingsContentControl.EngineVersionTextControl;
    internal ToggleSwitch EngineAutoUpdateToggleControl => AdvancedSettingsContentControl.EngineAutoUpdateToggleControl;
    internal NumberBox RpcPortNumberBoxControl => AdvancedSettingsContentControl.RpcPortNumberBoxControl;
    internal PasswordBox RpcSecretPasswordBoxControl => AdvancedSettingsContentControl.RpcSecretPasswordBoxControl;
    internal ToggleSwitch ExtensionAutoSubmitToggleSwitchControl => AdvancedSettingsContentControl.ExtensionAutoSubmitToggleSwitchControl;
    internal TextBlock ExtensionAutoSubmitStateTextControl => AdvancedSettingsContentControl.ExtensionAutoSubmitStateTextControl;
    internal NumberBox ExtensionApiPortNumberBoxControl => AdvancedSettingsContentControl.ExtensionApiPortNumberBoxControl;
    internal PasswordBox ExtensionApiSecretPasswordBoxControl => AdvancedSettingsContentControl.ExtensionApiSecretPasswordBoxControl;
    internal ComboBox LogLevelComboBoxControl => AdvancedSettingsContentControl.LogLevelComboBoxControl;
    internal TextBlock AdvancedPathsSummaryTextControl => AdvancedSettingsContentControl.AdvancedPathsSummaryTextControl;
    internal TextBlock LogPathsSummaryTextControl => AdvancedSettingsContentControl.LogPathsSummaryTextControl;
    internal ToggleSwitch ClipboardDetectionToggleSwitchControl => AdvancedSettingsContentControl.ClipboardDetectionToggleSwitchControl;
    internal TextBlock ClipboardDetectionStateTextControl => AdvancedSettingsContentControl.ClipboardDetectionStateTextControl;
    internal ToggleSwitch ClipboardHttpToggleSwitchControl => AdvancedSettingsContentControl.ClipboardHttpToggleSwitchControl;
    internal ToggleSwitch ClipboardFtpToggleSwitchControl => AdvancedSettingsContentControl.ClipboardFtpToggleSwitchControl;
    internal ToggleSwitch ClipboardMagnetToggleSwitchControl => AdvancedSettingsContentControl.ClipboardMagnetToggleSwitchControl;
    internal ToggleSwitch ClipboardEd2kToggleSwitchControl => AdvancedSettingsContentControl.ClipboardEd2kToggleSwitchControl;
    internal ToggleSwitch ClipboardThunderToggleSwitchControl => AdvancedSettingsContentControl.ClipboardThunderToggleSwitchControl;
    internal ToggleSwitch ClipboardBtHashToggleSwitchControl => AdvancedSettingsContentControl.ClipboardBtHashToggleSwitchControl;
    internal ToggleSwitch ProtocolMagnetToggleSwitchControl => AdvancedSettingsContentControl.ProtocolMagnetToggleSwitchControl;
    internal TextBlock ProtocolMagnetStateTextControl => AdvancedSettingsContentControl.ProtocolMagnetStateTextControl;
    internal ToggleSwitch ProtocolEd2kToggleSwitchControl => AdvancedSettingsContentControl.ProtocolEd2kToggleSwitchControl;
    internal TextBlock ProtocolEd2kStateTextControl => AdvancedSettingsContentControl.ProtocolEd2kStateTextControl;
    internal ToggleSwitch ProtocolThunderToggleSwitchControl => AdvancedSettingsContentControl.ProtocolThunderToggleSwitchControl;
    internal TextBlock ProtocolThunderStateTextControl => AdvancedSettingsContentControl.ProtocolThunderStateTextControl;
    internal ToggleSwitch ProtocolOmniDownToggleSwitchControl => AdvancedSettingsContentControl.ProtocolOmniDownToggleSwitchControl;
    internal TextBlock ProtocolOmniDownStateTextControl => AdvancedSettingsContentControl.ProtocolOmniDownStateTextControl;
    internal TextBlock SettingsAriaStatusTextControl => AdvancedSettingsContentControl.SettingsAriaStatusTextControl;
    internal StackPanel ProcessStatusSettingControlControl => AdvancedSettingsContentControl.ProcessStatusSettingControlControl;
    internal FontIcon AriaStartStopIconControl => AdvancedSettingsContentControl.AriaStartStopIconControl;
    internal Button AriaStartStopButtonControl => AdvancedSettingsContentControl.AriaStartStopButtonControl;
    internal Button AriaRestartButtonControl => AdvancedSettingsContentControl.AriaRestartButtonControl;

    // ── About controls ──

    internal TextBlock AboutVersionTextControl => AboutSettingsContentControl.AboutVersionTextControl;
    internal TextBlock AboutCloneCommandTextControl => AboutSettingsContentControl.AboutCloneCommandTextControl;

    // ── General / CloseBehavior forwarding ──

    internal void ApplyGeneralSettings(Models.Settings.GeneralSettings settings, bool isAutoStartEnabled)
    {
        if (_activePage is GeneralSettingsPage general && general.SectionContentControl is not null)
        {
            general.SectionContentControl.ApplyGeneralSettings(settings, isAutoStartEnabled);
        }
    }

    internal Models.Settings.GeneralSettings GetGeneralSettings(Models.Settings.GeneralSettings currentSettings) =>
        _activePage is GeneralSettingsPage general && general.SectionContentControl is not null
            ? general.SectionContentControl.GetGeneralSettings(currentSettings)
            : currentSettings;

    internal void ApplyCloseBehaviorSettings(Models.Settings.CloseBehaviorSettings settings)
    {
        if (_activePage is GeneralSettingsPage general && general.SectionContentControl is not null)
        {
            general.SectionContentControl.ApplyCloseBehaviorSettings(settings);
        }
    }

    internal void SetAutoStartEnabled(bool isEnabled)
    {
        if (_activePage is GeneralSettingsPage general && general.SectionContentControl is not null)
        {
            general.SectionContentControl.SetAutoStartEnabled(isEnabled);
        }
    }

    internal bool IsAutoStartEnabled =>
        _activePage is GeneralSettingsPage general && general.SectionContentControl is not null &&
        general.SectionContentControl.IsAutoStartEnabled;

    internal bool IsCloseToTrayEnabled =>
        _activePage is GeneralSettingsPage general && general.SectionContentControl is not null &&
        general.SectionContentControl.IsCloseToTrayEnabled;

    internal ScrollViewer? SettingsContentScrollViewerControl { get; set; }

    private static T? FindFirstDescendant<T>(DependencyObject parent)
        where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match)
            {
                return match;
            }

            T? descendant = FindFirstDescendant<T>(child);
            if (descendant is not null)
            {
                return descendant;
            }
        }

        return null;
    }

    // ── Search (applies to whichever section page is currently active) ──

    internal void ApplySearchFilter(string query)
    {
        foreach (SettingSearchEntry entry in GetActiveSearchEntries())
        {
            entry.ApplyFilter(query);
        }
    }

    private IEnumerable<SettingSearchEntry> GetActiveSearchEntries() => _activePage switch
    {
        GeneralSettingsPage general when general.SectionContentControl is not null => general.SectionContentControl.SearchEntries,
        DownloadSettingsPage download when download.SectionContentControl is not null => download.SectionContentControl.SearchEntries,
        BitTorrentSettingsPage bt when bt.SectionContentControl is not null => bt.SectionContentControl.SearchEntries,
        Ed2kSettingsPage ed2k when ed2k.SectionContentControl is not null => ed2k.SectionContentControl.SearchEntries,
        NetworkSettingsPage network when network.SectionContentControl is not null => network.SectionContentControl.SearchEntries,
        AdvancedSettingsPage advanced when advanced.SectionContentControl is not null => advanced.SectionContentControl.SearchEntries,
        AboutSettingsPage about when about.SectionContentControl is not null => about.SectionContentControl.SearchEntries,
        _ => Array.Empty<SettingSearchEntry>()
    };
}
