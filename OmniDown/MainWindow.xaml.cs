using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OmniDown.Models;
using OmniDown.Models.Settings;
using OmniDown.Services.BrowserExtension;
using OmniDown.Services.Downloads;
using OmniDown.Services.Ed2k;
using OmniDown.Services.Engine;
using OmniDown.Services.Host;
using OmniDown.Services.Localization;
using OmniDown.Services.Logging;
using OmniDown.Services.Notifications;
using OmniDown.Services.Rpc;
using OmniDown.Services.Settings;
using OmniDown.Services.Shell;
using OmniDown.Services.Storage;
using OmniDown.Services.Updating;
using OmniDown.Services.Widgets;
using OmniDown.Pages;
using OmniDown.ViewModels;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using WinRT.Interop;

namespace OmniDown
{
    public sealed partial class MainWindow : Window
    {
        private sealed record TorrentSelection(
            string Path,
            string DisplayName,
            byte[] Bytes,
            TorrentMetadata Metadata);

        private sealed record AriaRelatedSettingsSnapshot(
            GeneralSettings General,
            CloseBehaviorSettings CloseBehavior,
            bool IsAutoStartEnabled,
            DownloadSettings Download,
            BitTorrentSettings BitTorrent,
            NetworkSettings Network,
            Ed2kSettings Ed2k,
            AdvancedSettings Advanced);

        private enum SpeedLimitTargetMode
        {
            Global,
            Task
        }

        private const string CloneCommand = "git clone https://github.com/JordanQD/OmniDown.git";
        private readonly AppRuntimeHost _host;
        private readonly Aria2EngineHost _aria2EngineHost;
        private readonly Aria2RpcClient _aria2RpcClient;
        private readonly Ed2kBootstrapService _ed2kBootstrapService;
        private readonly Ed2kSearchService _ed2kSearchService;
        private readonly DownloadCoordinator _downloadCoordinator;
        private readonly SystemNotificationService _notifications;
        private readonly TaskbarProgressService _taskbarProgress;
        private readonly DispatcherTimer _statusMessageTimer = new();
        private string _rpcSecret = AdvancedSettings.Default.RpcSecret;
        private string _ariaPath = string.Empty;
        private readonly DownloadsPageViewModel _downloadsViewModel = new();
        private readonly ObservableCollection<DownloadTask> _visibleTasks = new();
        private readonly ObservableCollection<AppStatusMessage> _statusMessages = new();
        private readonly AutoStartService _autoStartService;
        private string _currentTaskFilter = "Home";
        private string _currentTaskCategoryFilter = "All";
        private TaskSortColumn _sortColumn = TaskSortColumn.CreatedAt;
        private bool _sortAscending = false;
        private bool _isUpdatingSelectAllCheckBox;
        private bool _isUpdatingTaskSelection;
        private bool _hasStartedInitialLoad;
        private bool _isDownloadSpeedLimitEnabled;
        private bool _isUploadSpeedLimitEnabled;
        private SpeedLimitTargetMode _speedLimitTargetMode = SpeedLimitTargetMode.Global;
        private string _speedLimitTaskGid = string.Empty;
        private int _taskDetailsSpeedLimitRequestId;
        private bool _isTaskDetailsPaneOpen;
        private bool _isTaskFilterPanelOpen;
        private long _currentGlobalDownloadSpeed;
        private long _currentGlobalUploadSpeed;
        private long _downloadLimitBytesPerSecond;
        private long _uploadLimitBytesPerSecond;
        private readonly AppSettingsStore _settingsStore;
        private readonly SettingsPageViewModel _settingsPageViewModel;
        private readonly nint _windowHandle;
        private bool _isExitRequested;
        private bool _isClosePromptOpen;
        private bool _isLoadingCloseBehaviorSettings;
        private bool _isLoadingGeneralSettings;
        private bool _isLoadingDownloadSettings;
        private bool _isLoadingBitTorrentSettings;
        private bool _isLoadingEd2kSettings;
        private bool _isLoadingNetworkSettings;
        private bool _isLoadingAdvancedSettings;
        private bool _isNewDownloadDialogOpen;
        private CancellationTokenSource? _ed2kSearchCancellation;
        private string _runningAriaSettingsSignature = string.Empty;
        private AriaRelatedSettingsSnapshot? _pendingAriaSettingsRollback;
        private AriaRelatedSettingsSnapshot? _restartAriaSettingsRollback;
        private bool _isSavingAriaSettings;
        private bool _isConfirmingUnsavedSettings;
        private bool _isRevertingNavigationSelection;
        private bool _isUpdatingDownloadFilterTokens;
        private bool _statusToastActionRestartsAria;
        private Action? _statusToastCustomAction;
        private bool _isHiding;
        private bool _isHiddenToTray;
        private CancellationTokenSource? _trayMemoryTrimCts;
        private string _lastStatusMessage = string.Empty;
        private string _lastStatusTechnicalDetails = string.Empty;
        private string _lastClipboardDownloadText = string.Empty;
        private DownloadsPage? _downloadsPage;
        private AppSettingsPage? _appSettingsPage;

        public ObservableCollection<DownloadTask> Tasks => _host.Tasks;

        internal MainWindow(AppRuntimeHost host)
        {
            _host = host;
            _aria2EngineHost = host.EngineHost;
            _aria2RpcClient = host.RpcClient;
            _ed2kBootstrapService = host.Ed2kBootstrapService;
            _ed2kSearchService = host.Ed2kSearchService;
            _downloadCoordinator = host.DownloadCoordinator;
            _notifications = host.Notifications;
            _autoStartService = host.AutoStartService;
            _settingsStore = host.SettingsStore;
            _settingsPageViewModel = host.SettingsViewModel;

            InitializeComponent();
            _downloadsPage = new DownloadsPage(_downloadsViewModel);
            WireMainPageEvents();
            _downloadsPage.TasksListView.ItemsSource = _visibleTasks;
            _downloadsPage.NotificationHistoryListView.ItemsSource = _statusMessages;
            ContentFrame.Navigate(
                typeof(SettingsNavigationHostPage),
                _downloadsPage,
                new Microsoft.UI.Xaml.Media.Animation.SuppressNavigationTransitionInfo());
            WinUIGallery.App.MainWindow.NavigationView = RootNavigation;
            _downloadsViewModel.AllTasks.Clear();
            SetTaskListLoading(true);
            _windowHandle = WindowNative.GetWindowHandle(this);
            SetWindowIcon();
            ConfigureMinimumWindowSize();
            LoadGeneralSettings();
            ApplyWindowPlacementOrDefault();
            _taskbarProgress = new TaskbarProgressService(_windowHandle);
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(AppTitleBar);
            AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
            AppWindow.Closing += MainWindow_Closing;

            TaskDetailsPane.DetailsCoordinator = _downloadCoordinator;
            Closed += MainWindow_Closed;
            _statusMessageTimer.Interval = TimeSpan.FromSeconds(3);
            _statusMessageTimer.Tick += StatusMessageTimer_Tick;

            _host.SnapshotUpdated += Host_SnapshotUpdated;
            _host.RefreshFailed += Host_RefreshFailed;
            _host.EngineStateChanged += Host_EngineStateChanged;
            _host.StatusMessageRaised += Host_StatusMessageRaised;
            _host.IsMainWindowVisible = true;

            LoadDownloadSettings();
            LoadBitTorrentSettings();
            LoadEd2kSettings();
            LoadNetworkSettings();
            LoadAdvancedSettings();
            if (!IsPreviewMode)
            {
                Clipboard.ContentChanged += Clipboard_ContentChanged;
                _ = AutoSyncBitTorrentTrackersIfNeededAsync();
                _ = AutoSyncEd2kBootstrapIfNeededAsync();
            }
            LoadSpeedLimitSettings();
            LoadCloseBehaviorSettings();
            UpdateSearchPlaceholder();
            UpdateDownloadsHeader("Home");
            UpdateStatsVisibility("Home");
            UpdateDashboard();
            UpdateGlobalSpeeds(_host.CurrentGlobalDownloadSpeed, _host.CurrentGlobalUploadSpeed);
            UpdateGlobalSpeedLimitText();
            UpdateAriaStatus();
            UpdateDebugStatus();
            UpdateTaskDetailsPane();
            ApplyToolbarTooltips();
            AppLogger.Info("App", IsPreviewMode ? "MainWindow initialized (Preview)" : "MainWindow initialized");
            InitializeBenchmarkServerIfEnabled();
            if (!IsPreviewMode)
            {
#if !OMNIDOWN_STORE_BUILD
                _ = CheckEngineUpdateAsync();
                AppUpdateCoordinator.StartBackgroundUpdateCheck(
                    DispatcherQueue,
                    Strings.Get,
                    (msg, actionLabel, onAction) => ShowActionableToast(msg, actionLabel, onAction),
                    NavigateToAboutSettings);
#endif
            }
        }

        private async Task CheckEngineUpdateAsync(bool isManual = false)
        {
#if OMNIDOWN_STORE_BUILD
            await Task.CompletedTask;
            return;
#else
            if (!isManual)
            {
                if (!AppPreferencesStore.EngineAutoUpdateEnabled) return;
            }

            try
            {
                EngineUpdateService updater = new();

                // Updates apply only to an aria2-next engine imported into writable app data.
                bool engineAvailable = updater.IsImportedEngineAvailable();
                if (!engineAvailable)
                {
                    if (isManual) ShowMessage(Strings.Get("EngineUpdateImportRequiredMessage"), InfoBarSeverity.Error);
                    return;
                }

                string importedPath = updater.GetImportedEnginePath();

                if (!File.Exists(importedPath))
                {
                    AppLogger.Info("EngineUpdater", "no imported engine found, skipping update check");
                    if (isManual) ShowMessage(Strings.Get("EngineUpdateImportedEngineMissingMessage"), InfoBarSeverity.Error);
                    return;
                }

                string currentVersion = await DetectEngineVersionAsync(importedPath);
                if (string.IsNullOrWhiteSpace(currentVersion))
                {
                    AppLogger.Info("EngineUpdater", "could not detect current engine version");
                    if (isManual) ShowMessage(Strings.Get("EngineUpdateVersionUnknownMessage"), InfoBarSeverity.Error);
                    return;
                }

                EngineUpdateCheckResult result = await updater.CheckForUpdateAsync(currentVersion, forceRefresh: isManual);

                if (!result.Succeeded)
                {
                    if (isManual) ShowUserError(UserErrorContext.EngineUpdateCheck, result.ErrorMessage);
                    return;
                }

                if (!result.UpdateAvailable)
                {
                    if (isManual) ShowMessage(Strings.Format("EngineUpdateCurrentMessage", currentVersion), InfoBarSeverity.Success);
                    return;
                }

                EngineUpdateInfo update = result.Update!;
                ShowMessage(Strings.Format("EngineUpdateDownloadingMessage", update.Version), InfoBarSeverity.Informational);

                bool wasRunning = _aria2EngineHost.IsRunning;
                if (wasRunning)
                {
                    await StopAriaAsync(showMessage: false);
                }

                bool installed = await updater.DownloadAndInstallAsync(update, importedPath);

                if (wasRunning)
                {
                    await StartAriaAsync();
                }

                if (installed)
                {
                    // Bust cache so next check reflects the new version
                    TryBustUpdateCache();
                    ShowMessage(Strings.Format("EngineUpdateInstalledMessage", update.Version), InfoBarSeverity.Success);
                }
                else
                {
                    ShowMessage(Strings.Format("EngineUpdateInstallFailedMessage", update.Version), InfoBarSeverity.Error);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warning("EngineUpdater", $"update check failed: {ex.Message}");
                if (isManual) ShowUserError(UserErrorContext.EngineUpdateCheck, ex);
            }
#endif
        }

        private static void TryBustUpdateCache()
        {
            try
            {
                string path = Path.Combine(AppPaths.LocalDataDirectory, "engine_update_cache.json");
                if (File.Exists(path)) File.Delete(path);
            }
            catch { }
        }

        private static async Task<string> DetectEngineVersionAsync(string executablePath)
        {
            try
            {
                System.Diagnostics.Process process = new()
                {
                    StartInfo = new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = executablePath,
                        ArgumentList = { "--version" },
                        CreateNoWindow = true,
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    }
                };
                process.Start();
                string output = await process.StandardOutput.ReadToEndAsync();
                await process.WaitForExitAsync();
                string firstLine = output.Split('\n', StringSplitOptions.RemoveEmptyEntries)[0].Trim();
                int idx = firstLine.LastIndexOf("version ", StringComparison.OrdinalIgnoreCase);
                return idx >= 0 ? firstLine[(idx + 8)..].Trim() : string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        private void WireMainPageEvents()
        {
            if (_downloadsPage == null) return;

            _downloadsPage.NewDownloadButtonClick += NewDownloadButton_Click;
            _downloadsPage.ResumeTasksButtonClick += ResumeTasksButton_Click;
            _downloadsPage.PauseTasksButtonClick += PauseTasksButton_Click;
            _downloadsPage.RecoverTasksButtonClick += RecoverTasksButton_Click;
            _downloadsPage.FinishMediaButtonClick += FinishMediaButton_Click;
            _downloadsPage.DeleteTasksButtonClick += DeleteTasksButton_Click;
            _downloadsPage.OpenSelectedTaskFileButtonClick += OpenSelectedTaskFileButton_Click;
            _downloadsPage.OpenSelectedTaskFolderButtonClick += OpenSelectedTaskFolderButton_Click;
            _downloadsPage.CopySelectedTaskLinksButtonClick += CopySelectedTaskLinksButton_Click;
            _downloadsPage.ClearCompletedTasksButtonClick += ClearCompletedTasksButton_Click;
            _downloadsPage.TaskDetailsButtonClick += TaskDetailsButton_Click;
            _downloadsPage.StatusBarSpeedButtonClick += StatusBarSpeedButton_Click;
            _downloadsPage.SpeedLimitButtonClick += SpeedLimitButton_Click;
            _downloadsPage.ApplySpeedLimitButtonClick += ApplySpeedLimitButton_Click;
            _downloadsPage.SortColumnMenuItemClick += SortColumnMenuItem_Click;
            _downloadsPage.SortDirectionMenuItemClick += SortDirectionMenuItem_Click;
            _downloadsPage.StatusToastActionButtonClick += StatusToastActionButton_Click;
            _downloadsPage.UploadLimitToggleSwitchToggled += UploadLimitToggleSwitch_Toggled;
            _downloadsPage.DownloadLimitToggleSwitchToggled += DownloadLimitToggleSwitch_Toggled;
            _downloadsPage.SelectAllTasksCheckBoxChecked += SelectAllTasksCheckBox_Checked;
            _downloadsPage.SelectAllTasksCheckBoxUnchecked += SelectAllTasksCheckBox_Unchecked;
            _downloadsPage.SelectAllTasksCheckBoxIndeterminate += SelectAllTasksCheckBox_Indeterminate;
            _downloadsPage.TaskCheckBoxChanged += TaskCheckBox_Changed;
            _downloadsPage.TasksListViewPointerPressed += TasksListView_PointerPressed;
            _downloadsPage.TaskIconSelectionBoxPointerEntered += TaskIconSelectionBox_PointerEntered;
            _downloadsPage.TaskIconSelectionBoxPointerExited += TaskIconSelectionBox_PointerExited;
            _downloadsPage.TasksListViewRightTapped += TasksListView_RightTapped;
            _downloadsPage.TasksListViewSelectionChanged += TasksListView_SelectionChanged;
            _downloadsPage.SortMenuFlyoutOpening += SortMenuFlyout_Opening;
            _downloadsPage.StatusToastInfoBarClosed += StatusToastInfoBar_Closed;
            _downloadsPage.TaskFilterButtonClick += TaskFilterButton_Click;
            _downloadsPage.TaskStatusFilterSelectionChanged += TaskStatusFilterTokenView_SelectionChanged;
            _downloadsPage.TaskCategoryFilterSelectionChanged += TaskCategoryFilterTokenView_SelectionChanged;
            _downloadsPage.SettingsSaveTeachingTipActionButtonClick += SettingsSaveTeachingTip_ActionButtonClick;
            _downloadsPage.SettingsSaveTeachingTipCloseButtonClick += SettingsSaveTeachingTip_CloseButtonClick;
            _downloadsPage.AriaRestartTeachingTipActionButtonClick += AriaRestartTeachingTip_ActionButtonClick;
            _downloadsPage.AriaRestartTeachingTipCloseButtonClick += AriaRestartTeachingTip_CloseButtonClick;
            _downloadsPage.TaskDetailsPane.SpeedLimitApplyRequested += TaskDetailsPane_SpeedLimitApplyRequested;
            _downloadsPage.TaskDetailsPane.MoveDownloadRequested += TaskDetailsPane_MoveDownloadRequested;
            _downloadsPage.TaskDetailsPane.ReplaceDownloadSourceRequested += TaskDetailsPane_ReplaceDownloadSourceRequested;
        }
    }
}
