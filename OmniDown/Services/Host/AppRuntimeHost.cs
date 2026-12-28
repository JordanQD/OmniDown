using Microsoft.UI.Dispatching;
using OmniDown.Models;
using OmniDown.Models.Settings;
using OmniDown.Services.BrowserExtension;
using OmniDown.Services.Downloads;
using OmniDown.Services.Ed2k;
using OmniDown.Services.Engine;
using OmniDown.Services.Localization;
using OmniDown.Services.Logging;
using OmniDown.Services.Notifications;
using OmniDown.Services.Rpc;
using OmniDown.Services.Settings;
using OmniDown.Services.Shell;
using OmniDown.Services.Storage;
using OmniDown.Services.Widgets;
using OmniDown.ViewModels;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace OmniDown.Services.Host;

internal sealed record HostStatusMessageEventArgs(
    string Message,
    int Severity,
    string? TechnicalDetails = null);

/// <summary>
/// Application-lifetime runtime host that owns aria2, downloads, polling,
/// browser extension API, notifications, widgets, and the system tray icon
/// independently of MainWindow.
/// </summary>
internal sealed class AppRuntimeHost : IDisposable
{
    private static readonly TimeSpan VisibleRefreshInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan BackgroundActiveRefreshInterval = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan BackgroundIdleRefreshInterval = TimeSpan.FromSeconds(10);

    private readonly DispatcherQueue _dispatcherQueue;
    private readonly Dictionary<string, string> _observedTaskStatuses = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, bool> _observedTaskDownloadCompletions = new(StringComparer.OrdinalIgnoreCase);
    private readonly WidgetSnapshotStore _widgetSnapshotStore = new();
    private WidgetUpdateService? _widgetUpdateService;
    private string _lastWidgetStateKey = string.Empty;
    private bool _isRefreshing;
    private bool _isInitialized;
    private bool _hasStartedEngineOnLaunch;
    private bool _isShutdownPrepared;
    private bool _isShuttingDown;
    private bool _hasTriggeredAutoShutdown;
    private bool _hasSeenActiveDownloadsForAutoShutdown;
    private bool _isMainWindowVisible;
    private bool _isDisposed;

    public bool IsPreviewMode { get; }
    public AppSettingsStore SettingsStore { get; } = new();
    public SettingsPageViewModel SettingsViewModel { get; }
    public AutoStartService AutoStartService { get; } = new();
    public Aria2EngineHost EngineHost { get; } = new();
    public Aria2RpcClient RpcClient { get; } = new();
    public Ed2kBootstrapService Ed2kBootstrapService { get; } = new();
    public Ed2kSearchService Ed2kSearchService { get; }
    public ObservableCollection<DownloadTask> Tasks { get; } = new();
    public DownloadCoordinator DownloadCoordinator { get; }
    public BrowserMediaService BrowserMediaService { get; }
    public BrowserExtensionApiServer BrowserExtensionApiServer { get; }
    public SystemNotificationService Notifications { get; }
    public TrayIconService? TrayIcon { get; }
    public BackgroundDownloadPump Pump { get; }

    public int RunningAriaRpcPort { get; set; }
    public string RunningAriaRpcSecret { get; set; } = string.Empty;
    public long CurrentGlobalDownloadSpeed { get; private set; }
    public long CurrentGlobalUploadSpeed { get; private set; }
    public bool HasTriggeredAutoShutdown => _hasTriggeredAutoShutdown;

    public bool IsMainWindowVisible
    {
        get => _isMainWindowVisible;
        set
        {
            if (_isMainWindowVisible == value)
            {
                return;
            }

            _isMainWindowVisible = value;
            if (value)
            {
                Pump.Wake();
            }
        }
    }

    public event EventHandler? TrayShowRequested;
    public event EventHandler? TrayOpenSettingsRequested;
    public event EventHandler? TrayExitRequested;
    public event EventHandler<DownloadSnapshot>? SnapshotUpdated;
    public event EventHandler<Exception>? RefreshFailed;
    public event EventHandler? EngineStateChanged;
    public event EventHandler<HostStatusMessageEventArgs>? StatusMessageRaised;
    public event Func<BrowserExtensionAddRequest, string, string?, string?, Dictionary<string, object>?, Task<BrowserExtensionAddResponse>>? InteractiveExtensionAddRequested;

    public AppRuntimeHost(DispatcherQueue dispatcherQueue, SystemNotificationService notifications, bool isPreviewMode = false)
    {
        IsPreviewMode = isPreviewMode;
        _dispatcherQueue = dispatcherQueue;
        Notifications = notifications;
        SettingsViewModel = new SettingsPageViewModel(SettingsStore);

        if (!IsPreviewMode)
        {
            AppLogger.PrepareLogFile(AppPaths.AppLogPath);
        }

        LoadAllSettingsData();

        if (!IsPreviewMode && SettingsViewModel.GeneralSettings.AutoClearCompletedOnExit)
        {
            PurgeCompletedTasksFromCacheFile();
        }

        DownloadCoordinator = new DownloadCoordinator(RpcClient, Tasks, enablePersistence: !IsPreviewMode)
        {
            DeleteTorrentAfterComplete = SettingsViewModel.DownloadSettings.DeleteTorrentAfterComplete
        };
        Ed2kSearchService = new Ed2kSearchService(RpcClient);
        BrowserMediaService = new BrowserMediaService(
            RpcClient,
            () => (SettingsViewModel.DownloadSettings.DownloadDirectory, SettingsViewModel.DownloadSettings.SplitCount),
            DownloadCoordinator.SetMediaProbeHidden,
            DownloadCoordinator.PublishMediaDownloadAsync);
        BrowserExtensionApiServer = new BrowserExtensionApiServer(
            HandleBrowserExtensionAddAsync,
            HandleBrowserExtensionStatAsync,
            PauseAllBrowserExtensionTasksAsync,
            ResumeAllBrowserExtensionTasksAsync,
            GetBrowserExtensionVersion,
            HandleBrowserExtensionTasksAsync,
            HandleBrowserExtensionTaskActionAsync,
            HandleBrowserMediaAsync);

        if (!IsPreviewMode)
        {
            TrayIcon = new TrayIconService(ResolveAssetPath("Assets", "OmniDown.ico"), () => EngineHost.IsRunning);
            UpdateTrayLabels();
            TrayIcon.ShowRequested += (_, _) => _dispatcherQueue.TryEnqueue(() => TrayShowRequested?.Invoke(this, EventArgs.Empty));
            TrayIcon.ResumeAllRequested += (_, _) => _dispatcherQueue.TryEnqueue(() => _ = ResumeAllFromTrayAsync());
            TrayIcon.PauseAllRequested += (_, _) => _dispatcherQueue.TryEnqueue(() => _ = PauseAllFromTrayAsync());
            TrayIcon.OpenSettingsRequested += (_, _) => _dispatcherQueue.TryEnqueue(() => TrayOpenSettingsRequested?.Invoke(this, EventArgs.Empty));
            TrayIcon.ExitRequested += (_, _) => _dispatcherQueue.TryEnqueue(() => TrayExitRequested?.Invoke(this, EventArgs.Empty));
        }

        Pump = new BackgroundDownloadPump(
            _dispatcherQueue,
            RefreshDownloadsAsync,
            GetRefreshInterval);

        RecordObservedTaskStatuses();
    }

    public void UpdateTrayLabels()
    {
        TrayIcon?.UpdateLabels(
            Strings.Get("TrayTooltipText"),
            Strings.Get("TrayResumeAllMenuItemText"),
            Strings.Get("TrayPauseAllMenuItemText"),
            Strings.Get("TraySettingsMenuItemText"),
            Strings.Get("TrayExitMenuItemText"));
    }

    private async Task ResumeAllFromTrayAsync()
    {
        if (!EngineHost.IsRunning)
        {
            return;
        }

        try
        {
            await DownloadCoordinator.ResumeAllReadyDownloadsAsync();
            await RefreshDownloadsAsync();
        }
        catch (Exception ex)
        {
            AppLogger.Warning("Tray", $"ResumeAll failed: {ex.Message}");
        }
    }

    private async Task PauseAllFromTrayAsync()
    {
        if (!EngineHost.IsRunning)
        {
            return;
        }

        try
        {
            await RpcClient.ForcePauseAllAsync();
            await RefreshDownloadsAsync();
        }
        catch (Exception ex)
        {
            AppLogger.Warning("Tray", $"PauseAll failed: {ex.Message}");
        }
    }

    public void Initialize()
    {
        if (_isInitialized)
        {
            return;
        }

        _isInitialized = true;
        if (IsPreviewMode)
        {
            return;
        }

        Notifications.Register();
        StartBrowserExtensionApiServer();
        AppLogger.Info("Host", "AppRuntimeHost initialized");
    }

    public void LoadAllSettingsData()
    {
        SettingsViewModel.LoadGeneralSettings();
        SettingsViewModel.LoadCloseBehaviorSettings();
        SettingsViewModel.LoadDownloadSettings();
        SettingsViewModel.LoadBitTorrentSettings();
        SettingsViewModel.LoadEd2kSettings();
        SettingsViewModel.LoadNetworkSettings();
        SettingsViewModel.LoadAdvancedSettings();
        SettingsViewModel.LoadSpeedLimitSettings();

        AdvancedSettings adv = SettingsViewModel.AdvancedSettings;
        if (IsPreviewMode)
        {
            return;
        }

        AppLogger.Configure(adv.LogLevel);
        bool magnet = adv.ProtocolMagnetEnabled;
        bool ed2k = adv.ProtocolEd2kEnabled;
        bool thunder = adv.ProtocolThunderEnabled;
        bool omnidown = adv.ProtocolOmniDownEnabled;
        _ = Task.Run(() =>
        {
            try
            {
                ProtocolAssociationService.Synchronize(magnet, ed2k, thunder, omnidown);
            }
            catch
            {
            }
        });
    }

    public void StartBrowserExtensionApiServer()
    {
        AdvancedSettings settings = SettingsViewModel.AdvancedSettings;
        try
        {
            BrowserExtensionApiServer.Start(settings.ExtensionApiPort, settings.ExtensionApiSecret);
        }
        catch (Exception ex)
        {
            UserErrorPresentation presentation = UserErrorMessages.Create(UserErrorContext.BrowserExtensionApi, ex);
            StatusMessageRaised?.Invoke(this, new HostStatusMessageEventArgs(presentation.Message, 2, presentation.TechnicalDetails));
        }
    }

    public async Task<Aria2EngineStartResult> StartEngineOnLaunchAsync()
    {
        if (IsPreviewMode)
        {
            _hasStartedEngineOnLaunch = true;
            return Aria2EngineStartResult.Success("Preview mode", string.Empty, Environment.ProcessId);
        }

        if (_hasStartedEngineOnLaunch)
        {
            return EngineHost.IsRunning
                ? Aria2EngineStartResult.Success($"aria2 is running, PID {EngineHost.ProcessId ?? 0}.", string.Empty, EngineHost.ProcessId ?? 0)
                : await EnsureAria2StartedAsync();
        }

        _hasStartedEngineOnLaunch = true;
        Aria2EngineStartResult result = await EnsureAria2StartedAsync();
        if (result.Started)
        {
            await ResumeDownloadsOnLaunchAsync();
        }

        return result;
    }

    public async Task<Aria2EngineStartResult> EnsureAria2StartedAsync()
    {
        if (IsPreviewMode)
        {
            return Aria2EngineStartResult.Success("Preview mode", string.Empty, Environment.ProcessId);
        }

        AdvancedSettings advancedSettings = SettingsViewModel.AdvancedSettings;
        int rpcPort = advancedSettings.RpcPort;
        string rpcSecret = advancedSettings.RpcSecret;
        DownloadSettings downloadSettings = SettingsViewModel.DownloadSettings;
        AppLogger.Info("Aria2Startup", $"ensure-start rpcPort={rpcPort} downloadDir={downloadSettings.DownloadDirectory}");
        RpcClient.Configure(rpcPort, rpcSecret);

        if (advancedSettings.EngineType != Aria2EngineType.Aria2c)
        {
            try
            {
                await Ed2kBootstrapService.EnsureAvailableAsync(SettingsViewModel.Ed2kSettings);
            }
            catch (Exception ex)
            {
                AppLogger.Warning("ED2K", $"bootstrap preparation skipped: {ex.Message}");
            }
        }

        Aria2EngineStartResult result = await EngineHost.StartAsync(new Aria2EngineOptions(
            string.IsNullOrWhiteSpace(advancedSettings.Aria2Path) ? null : advancedSettings.Aria2Path,
            advancedSettings.EngineType,
            rpcPort,
            downloadSettings.DownloadDirectory,
            rpcSecret,
            SettingsViewModel.NetworkSettings.UseSystemProxy,
            downloadSettings.MaxConcurrentDownloads,
            downloadSettings.SplitCount,
            downloadSettings.MaxConnectionPerServer,
            downloadSettings.ContinueDownloads,
            downloadSettings.RemoteTime,
            downloadSettings.MaxTries,
            downloadSettings.RetryWaitSeconds,
            SettingsViewModel.NetworkSettings,
            SettingsViewModel.BitTorrentSettings,
            SettingsViewModel.Ed2kSettings,
            advancedSettings));

        if (!result.Started)
        {
            EngineStateChanged?.Invoke(this, EventArgs.Empty);
            return result;
        }

        try
        {
            await RpcClient.PingAsync();
            AppLogger.Info("Aria2Startup", "RPC ping succeeded");
            await ApplyConfiguredSpeedLimitsAsync();
            Pump.Start();
            await DownloadCoordinator.PurgeCompletedResultsFromAria2SessionAsync();
            await RefreshDownloadsAsync();
        }
        catch (Exception ex)
        {
            AppLogger.Error("Aria2Startup", ex);
            EngineHost.Stop();
            EngineStateChanged?.Invoke(this, EventArgs.Empty);
            return Aria2EngineStartResult.Failure(
                Aria2EngineStartFailureKind.RpcUnavailable,
                $"aria2 started but RPC is not reachable: {ex}");
        }

        RunningAriaRpcPort = rpcPort;
        RunningAriaRpcSecret = rpcSecret;
        EngineStateChanged?.Invoke(this, EventArgs.Empty);
        return result;
    }

    public async Task ApplyConfiguredSpeedLimitsAsync()
    {
        if (!EngineHost.IsRunning)
        {
            return;
        }

        SpeedLimitSettings limits = SettingsViewModel.SpeedLimitSettings;
        long downloadBytes = limits.DownloadEnabled ? ToBytesPerSecond(limits.DownloadValue, limits.DownloadUnit) : 0;
        long uploadBytes = limits.UploadEnabled ? ToBytesPerSecond(limits.UploadValue, limits.UploadUnit) : 0;
        try
        {
            await RpcClient.ChangeGlobalOptionAsync(new Dictionary<string, string>
            {
                ["max-overall-download-limit"] = downloadBytes.ToString(CultureInfo.InvariantCulture),
                ["max-overall-upload-limit"] = uploadBytes.ToString(CultureInfo.InvariantCulture)
            });
        }
        catch (Exception ex)
        {
            AppLogger.Warning("SpeedLimit", $"Failed to apply global speed limits: {ex.Message}");
        }
    }

    private static long ToBytesPerSecond(double value, string unit)
    {
        if (value <= 0)
        {
            return 0;
        }

        double multiplier = unit.ToUpperInvariant() switch
        {
            "MB/S" => 1024d * 1024d,
            "KB/S" => 1024d,
            _ => 1024d
        };
        return (long)Math.Round(value * multiplier);
    }

    public async Task StopAriaAsync()
    {
        AppLogger.Info("Aria2Command", "stop requested");
        Pump.Stop();
        await SaveAriaSessionIfRunningAsync();
        await EngineHost.ShutdownAsync(RpcClient);
        RunningAriaRpcPort = 0;
        RunningAriaRpcSecret = string.Empty;
        CurrentGlobalDownloadSpeed = 0;
        CurrentGlobalUploadSpeed = 0;
        EngineStateChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task SaveAriaSessionIfRunningAsync()
    {
        if (!EngineHost.IsRunning)
        {
            return;
        }

        try
        {
            AppLogger.Info("Aria2Shutdown", "saving aria2 session");
            if (RunningAriaRpcPort > 0 && !string.IsNullOrWhiteSpace(RunningAriaRpcSecret))
            {
                RpcClient.Configure(RunningAriaRpcPort, RunningAriaRpcSecret);
            }

            await DownloadCoordinator.RemoveCompletedDownloadResultsAsync();
            await RpcClient.SaveSessionAsync();
            await Task.Delay(500);
        }
        catch (Exception ex)
        {
            AppLogger.Warning("Aria2Shutdown", $"save session failed: {ex.Message}");
        }
        finally
        {
            AdvancedSettings advancedSettings = SettingsViewModel.AdvancedSettings;
            RpcClient.Configure(advancedSettings.RpcPort, advancedSettings.RpcSecret);
        }
    }

    public async Task RefreshDownloadsAsync()
    {
        if (IsPreviewMode)
        {
            return;
        }

        if (_isRefreshing || !EngineHost.IsRunning)
        {
            if (!EngineHost.IsRunning)
            {
                CurrentGlobalDownloadSpeed = 0;
                CurrentGlobalUploadSpeed = 0;
            }

            return;
        }

        _isRefreshing = true;
        try
        {
            DownloadSnapshot snapshot = await DownloadCoordinator.RefreshAsync();
            CurrentGlobalDownloadSpeed = snapshot.DownloadSpeed;
            CurrentGlobalUploadSpeed = snapshot.UploadSpeed;

            ShowTaskStatusNotifications();
            UpdateWidgets(snapshot);
            UpdateSystemSleepOverride();
            TryAutoShutdownWhenDownloadsComplete();

            SnapshotUpdated?.Invoke(this, snapshot);
        }
        catch (Exception ex)
        {
            AppLogger.Warning("Aria2Refresh", ex.Message);
            RefreshFailed?.Invoke(this, ex);
        }
        finally
        {
            _isRefreshing = false;
        }
    }

    public void RecordObservedTaskStatuses()
    {
        _observedTaskStatuses.Clear();
        _observedTaskDownloadCompletions.Clear();
        foreach (DownloadTask task in Tasks)
        {
            _observedTaskStatuses[task.Gid] = task.Status;
            _observedTaskDownloadCompletions[task.Gid] = IsTaskDownloadContentCompleted(task);
        }
    }

    public void RecordObservedTaskStatus(DownloadTask task)
    {
        _observedTaskStatuses[task.Gid] = task.Status;
        _observedTaskDownloadCompletions[task.Gid] = IsTaskDownloadContentCompleted(task);
    }

    public void ShowTaskAddedNotification(DownloadTask task)
    {
        if (SettingsViewModel.GeneralSettings.SystemNotificationsEnabled &&
            SettingsViewModel.GeneralSettings.DownloadStartNotificationsEnabled)
        {
            Notifications.ShowTaskAdded(task);
        }
    }

    public bool TryHandleNotificationWithoutWindow(TaskNotificationInvokedEventArgs args)
    {
        if (!SystemNotificationService.IsOpenDownloadedAction(args.Action))
        {
            return false;
        }

        if (args.Action == SystemNotificationService.ActionOpenDownloadedFile)
        {
            string? filePath = ResolveNotificationFilePath(args);
            if (!string.IsNullOrWhiteSpace(filePath) && (File.Exists(filePath) || Directory.Exists(filePath)))
            {
                OpenShellTarget(filePath);
                return true;
            }

            return false;
        }

        if (args.Action == SystemNotificationService.ActionOpenDownloadedFolder)
        {
            string? filePath = ResolveNotificationFilePath(args);
            string? folderPath = ResolveNotificationFolderPath(args, filePath);
            string? resolved = !string.IsNullOrWhiteSpace(folderPath)
                ? folderPath
                : string.IsNullOrWhiteSpace(filePath)
                    ? null
                    : Path.GetDirectoryName(filePath);
            if (!string.IsNullOrWhiteSpace(resolved) && Directory.Exists(resolved))
            {
                OpenShellTarget(resolved);
                return true;
            }
        }

        return false;
    }

    public async Task PrepareDownloadsForShutdownAsync()
    {
        if (_isShutdownPrepared)
        {
            return;
        }

        _isShutdownPrepared = true;
        if (!EngineHost.IsRunning)
        {
            return;
        }

        try
        {
            if (SettingsViewModel.GeneralSettings.PauseActiveOnExit)
            {
                DownloadTask[] activeTasks = Tasks
                    .Where(task => task.IsAria2SessionAttached && IsActiveTransferTask(task))
                    .ToArray();
                if (activeTasks.Length > 0)
                {
                    await DownloadCoordinator.PauseAsync(activeTasks);
                }
            }

            if (SettingsViewModel.GeneralSettings.AutoClearCompletedOnExit)
            {
                await DownloadCoordinator.ClearCompletedAsync(deleteFiles: false);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warning("Shutdown", $"prepare downloads failed: {ex.Message}");
        }
    }

    public async Task ShutdownAsync()
    {
        if (_isShuttingDown)
        {
            return;
        }

        _isShuttingDown = true;
        if (IsPreviewMode)
        {
            Pump.Stop();
            TrayIcon?.Dispose();
            BrowserExtensionApiServer.Dispose();
            RpcClient.Dispose();
            Ed2kBootstrapService.Dispose();
            EngineHost.Dispose();
            return;
        }

        AppLogger.Info("Host", "AppRuntimeHost shutting down");
        Pump.Stop();
        SystemSleepOverrideService.Release();
        await PrepareDownloadsForShutdownAsync();
        DownloadCoordinator.FlushTaskCache();
        await SaveAriaSessionIfRunningAsync();
        Notifications.Unregister();
        TrayIcon?.Dispose();
        BrowserExtensionApiServer.Dispose();
        await EngineHost.ShutdownAsync(RpcClient);
        RpcClient.Dispose();
        Ed2kBootstrapService.Dispose();
        EngineHost.Dispose();
        AppLogger.Info("Host", "AppRuntimeHost shut down");
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        Pump.Dispose();
        TrayIcon?.Dispose();
        BrowserExtensionApiServer.Dispose();
        RpcClient.Dispose();
        Ed2kBootstrapService.Dispose();
        EngineHost.Dispose();
    }

    // ── Adaptive Polling Interval ──

    private TimeSpan GetRefreshInterval()
    {
        if (_isMainWindowVisible)
        {
            return VisibleRefreshInterval;
        }

        bool hasActiveOrWaiting = Tasks.Any(task => IsRunningDownloadTask(task) || IsWaitingTask(task));
        return hasActiveOrWaiting ? BackgroundActiveRefreshInterval : BackgroundIdleRefreshInterval;
    }

    // ── Startup Resume & Cache Purge ──

    private async Task ResumeDownloadsOnLaunchAsync()
    {
        if (!SettingsViewModel.GeneralSettings.ResumeDownloadsOnLaunch || !EngineHost.IsRunning)
        {
            return;
        }

        DownloadTask[] pausedTasks = Tasks
            .Where(task => task.IsAria2SessionAttached && IsPausedTask(task) && IsDownloadingTask(task))
            .ToArray();
        if (pausedTasks.Length == 0)
        {
            return;
        }

        try
        {
            await DownloadCoordinator.ResumeAsync(pausedTasks);
            await RefreshDownloadsAsync();
        }
        catch (Exception ex)
        {
            AppLogger.Warning("Startup", $"ResumeDownloadsOnLaunch failed: {ex.Message}");
        }
    }

    private static void PurgeCompletedTasksFromCacheFile()
    {
        string cachePath = Path.Combine(AppPaths.LocalDataDirectory, "tasks.json");
        if (!File.Exists(cachePath))
        {
            return;
        }

        try
        {
            string json = File.ReadAllText(cachePath);
            List<CachedDownloadTask>? cached = JsonSerializer.Deserialize<List<CachedDownloadTask>>(json);
            if (cached is null)
            {
                return;
            }

            List<CachedDownloadTask> filtered = cached
                .Where(entry => !entry.Status.Contains("complete", StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (filtered.Count == cached.Count)
            {
                return;
            }

            AppLogger.Info("Startup", $"PurgeCompletedTasks: removing {cached.Count - filtered.Count} completed tasks from cache");
            File.WriteAllText(cachePath, JsonSerializer.Serialize(filtered, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex)
        {
            AppLogger.Warning("Startup", $"PurgeCompletedTasksFromCacheFile failed: {ex.Message}");
        }
    }

    // ── Background Notifications, Widgets, Sleep & Auto-Shutdown ──

    private void ShowTaskStatusNotifications()
    {
        HashSet<string> currentGids = new(StringComparer.OrdinalIgnoreCase);
        foreach (DownloadTask task in Tasks)
        {
            currentGids.Add(task.Gid);
            if (_observedTaskStatuses.TryGetValue(task.Gid, out string? previousStatus))
            {
                bool wasDownloadContentCompleted =
                    _observedTaskDownloadCompletions.TryGetValue(task.Gid, out bool observedCompleted) && observedCompleted;
                bool isDownloadContentCompleted = IsTaskDownloadContentCompleted(task);
                if (!wasDownloadContentCompleted && isDownloadContentCompleted)
                {
                    if (IsAutoDownloadedMetadataTask(task))
                    {
                        ShowTaskAddedNotification(task);
                    }
                    else if (SettingsViewModel.GeneralSettings.SystemNotificationsEnabled &&
                             SettingsViewModel.GeneralSettings.DownloadCompleteNotificationsEnabled)
                    {
                        Notifications.ShowDownloadCompleted(task);
                    }
                }

                if (!IsCompletedTaskStatus(previousStatus) &&
                    IsCompletedTask(task) &&
                    ShouldShowTaskCompletedAfterSeedingNotification(task) &&
                    SettingsViewModel.GeneralSettings.SystemNotificationsEnabled &&
                    SettingsViewModel.GeneralSettings.DownloadCompleteNotificationsEnabled)
                {
                    Notifications.ShowTaskCompleted(task);
                }
                else if (!IsErrorTaskStatus(previousStatus) && IsErrorTaskStatus(task.Status))
                {
                    AppLogger.Warning("DownloadTask", $"failed gid={task.Gid} errorCode={task.ErrorCode} message={task.ErrorMessage}");
                    if (SettingsViewModel.GeneralSettings.SystemNotificationsEnabled &&
                        SettingsViewModel.GeneralSettings.DownloadCompleteNotificationsEnabled)
                    {
                        Notifications.ShowDownloadFailed(task);
                    }
                }
            }

            _observedTaskStatuses[task.Gid] = task.Status;
            _observedTaskDownloadCompletions[task.Gid] = IsTaskDownloadContentCompleted(task);
        }

        foreach (string staleGid in _observedTaskStatuses.Keys.Except(currentGids, StringComparer.OrdinalIgnoreCase).ToArray())
        {
            _observedTaskStatuses.Remove(staleGid);
            _observedTaskDownloadCompletions.Remove(staleGid);
        }
    }

    private void UpdateWidgets(DownloadSnapshot snapshot)
    {
        try
        {
            var widgetSnapshot = WidgetSnapshot.FromTasks(
                Tasks, snapshot.DownloadSpeed, snapshot.UploadSpeed, EngineHost.IsRunning);
            string stateKey = BuildWidgetStateKey(widgetSnapshot);
            if (string.Equals(stateKey, _lastWidgetStateKey, StringComparison.Ordinal))
            {
                return;
            }

            _lastWidgetStateKey = stateKey;
            _ = _widgetSnapshotStore.SaveAsync(widgetSnapshot);
            (_widgetUpdateService ??= new WidgetUpdateService()).UpdateAll(widgetSnapshot);
        }
        catch
        {
            // Widget updates are best-effort.
        }
    }

    private static string BuildWidgetStateKey(WidgetSnapshot snapshot)
    {
        StringBuilder sb = new(128);
        sb.Append(snapshot.EngineRunning ? '1' : '0').Append('|')
          .Append(snapshot.DownloadSpeed).Append('|')
          .Append(snapshot.UploadSpeed).Append('|')
          .Append(snapshot.ActiveCount).Append('|')
          .Append(snapshot.WaitingCount).Append('|')
          .Append(snapshot.PausedCount).Append('|')
          .Append(snapshot.CompletedCount).Append('|')
          .Append(snapshot.ErrorCount);
        foreach (WidgetTaskSummary task in snapshot.Tasks)
        {
            sb.Append(';').Append(task.Gid)
              .Append(':').Append(task.Status)
              .Append(':').Append(task.CompletedLength)
              .Append(':').Append(task.TotalLength)
              .Append(':').Append(task.DownloadSpeed);
        }

        return sb.ToString();
    }

    public void UpdateSystemSleepOverride()
    {
        bool shouldStayAwake = SettingsViewModel.GeneralSettings.PreventSleepWhileDownloading &&
            Tasks.Any(task => task.Status.Contains("download", StringComparison.OrdinalIgnoreCase));

        if (shouldStayAwake)
        {
            SystemSleepOverrideService.KeepSystemAwake();
        }
        else
        {
            SystemSleepOverrideService.Release();
        }
    }

    private async void TryAutoShutdownWhenDownloadsComplete()
    {
        if (!SettingsViewModel.GeneralSettings.AutoShutdownWhenComplete || _hasTriggeredAutoShutdown)
        {
            return;
        }

        bool hasCompletedTask = Tasks.Any(IsCompletedTask);
        bool hasRunningTask = Tasks.Any(IsActiveTransferTask);
        if (hasRunningTask)
        {
            _hasSeenActiveDownloadsForAutoShutdown = true;
            return;
        }

        if (!hasCompletedTask || !_hasSeenActiveDownloadsForAutoShutdown)
        {
            return;
        }

        _hasTriggeredAutoShutdown = true;
        _isShutdownPrepared = true;
        try
        {
            if (SettingsViewModel.GeneralSettings.AutoClearCompletedOnExit)
            {
                await DownloadCoordinator.ClearCompletedAsync(deleteFiles: false);
            }

            await SaveAriaSessionIfRunningAsync();
        }
        catch
        {
        }

        try
        {
            SystemShutdownService.ShutdownNow();
        }
        catch (Exception ex)
        {
            UserErrorPresentation presentation = UserErrorMessages.Create(UserErrorContext.AutoShutdown, ex);
            StatusMessageRaised?.Invoke(this, new HostStatusMessageEventArgs(presentation.Message, 2, presentation.TechnicalDetails));
        }
    }

    // ── Headless Browser Extension API Handlers ──

    private Task<BrowserMediaResponse> HandleBrowserMediaAsync(string method, string path, string body)
    {
        TaskCompletionSource<BrowserMediaResponse> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_dispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                completion.TrySetResult(EngineHost.IsRunning
                    ? await BrowserMediaService.HandleAsync(method, path, body)
                    : BrowserMediaResponse.Error(503, "unavailable"));
            }
            catch
            {
                completion.TrySetResult(BrowserMediaResponse.Error(503, "unavailable"));
            }
        }))
        {
            completion.TrySetResult(BrowserMediaResponse.Error(503, "unavailable"));
        }

        return completion.Task;
    }

    private Task<BrowserExtensionStatResponse> HandleBrowserExtensionStatAsync()
    {
        TaskCompletionSource<BrowserExtensionStatResponse> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_dispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                Aria2GlobalStat stat = EngineHost.IsRunning
                    ? await RpcClient.GetGlobalStatAsync()
                    : new Aria2GlobalStat();
                completion.TrySetResult(new BrowserExtensionStatResponse(
                    stat.DownloadSpeed,
                    stat.UploadSpeed,
                    stat.NumActive,
                    stat.NumWaiting,
                    stat.NumStopped,
                    stat.NumStoppedTotal));
            }
            catch
            {
                completion.TrySetResult(new BrowserExtensionStatResponse("0", "0", "0", "0", "0", "0"));
            }
        }))
        {
            completion.TrySetResult(new BrowserExtensionStatResponse("0", "0", "0", "0", "0", "0"));
        }

        return completion.Task;
    }

    private async Task<BrowserExtensionTasksResponse> HandleBrowserExtensionTasksAsync()
    {
        BrowserExtensionStatResponse stat = await HandleBrowserExtensionStatAsync();
        TaskCompletionSource<BrowserExtensionTasksResponse> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_dispatcherQueue.TryEnqueue(() =>
        {
            BrowserExtensionTaskSnapshot[] tasks = Tasks
                .Take(100)
                .Select(task => new BrowserExtensionTaskSnapshot(
                    task.Gid, task.Name, ToExtensionTaskStatus(task.Status),
                    task.TotalLength.ToString(CultureInfo.InvariantCulture),
                    task.CompletedLength.ToString(CultureInfo.InvariantCulture),
                    task.DownloadSpeed.ToString(CultureInfo.InvariantCulture)))
                .ToArray();
            completion.SetResult(new(stat, tasks));
        }))
        {
            return new(stat, []);
        }

        return await completion.Task;
    }

    private Task<BrowserExtensionActionResponse> PauseAllBrowserExtensionTasksAsync() =>
        RunBrowserExtensionTaskActionAsync(() => RpcClient.ForcePauseAllAsync(), "ok");

    private Task<BrowserExtensionActionResponse> ResumeAllBrowserExtensionTasksAsync() =>
        RunBrowserExtensionTaskActionAsync(() => DownloadCoordinator.ResumeAllReadyDownloadsAsync(), "ok");

    private Task<BrowserExtensionActionResponse> HandleBrowserExtensionTaskActionAsync(string gid, string action)
    {
        return RunBrowserExtensionTaskActionAsync(async () =>
        {
            DownloadTask task = Tasks.FirstOrDefault(
                item => string.Equals(item.Gid, gid, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException("The download task was not found.");
            switch (action)
            {
                case "pause":
                    await DownloadCoordinator.PauseAsync(new[] { task });
                    break;
                case "resume":
                    await DownloadCoordinator.ResumeAsync(new[] { task });
                    break;
                case "reveal":
                    string directory = ResolveTaskFolderPath(task);
                    if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
                    {
                        throw new DirectoryNotFoundException("The download folder was not found.");
                    }

                    OpenShellTarget(directory);
                    break;
            }
        }, "ok");
    }

    private Task<BrowserExtensionActionResponse> RunBrowserExtensionTaskActionAsync(
        Func<Task> action,
        string successStatus)
    {
        TaskCompletionSource<BrowserExtensionActionResponse> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_dispatcherQueue.TryEnqueue(async () =>
        {
            if (!EngineHost.IsRunning)
            {
                completion.TrySetResult(new BrowserExtensionActionResponse("error", "Engine not running."));
                return;
            }

            try
            {
                await action();
                await RefreshDownloadsAsync();
                completion.TrySetResult(new BrowserExtensionActionResponse(successStatus, null));
            }
            catch (Exception ex)
            {
                completion.TrySetResult(new BrowserExtensionActionResponse(
                    "error",
                    UserErrorMessages.Create(UserErrorContext.TaskOperation, ex).Message));
            }
        }))
        {
            completion.TrySetResult(new BrowserExtensionActionResponse("error", "Dispatcher is not available."));
        }

        return completion.Task;
    }

    private Task<BrowserExtensionAddResponse> HandleBrowserExtensionAddAsync(BrowserExtensionAddRequest request)
    {
        TaskCompletionSource<BrowserExtensionAddResponse> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_dispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                BrowserExtensionAddResponse result = await HandleBrowserExtensionAddOnUiThreadAsync(request);
                completion.TrySetResult(result);
            }
            catch (Exception ex)
            {
                completion.TrySetResult(new BrowserExtensionAddResponse(
                    "error",
                    null,
                    UserErrorMessages.Create(UserErrorContext.BrowserExtensionAdd, ex).Message));
            }
        }))
        {
            completion.TrySetResult(new BrowserExtensionAddResponse("error", null, "Dispatcher is not available."));
        }

        return completion.Task;
    }

    private async Task<BrowserExtensionAddResponse> HandleBrowserExtensionAddOnUiThreadAsync(BrowserExtensionAddRequest request)
    {
        if (request.VerifiedHandoff || request.Verify == true)
        {
            return await HandleVerifiedBrowserDownloadAsync(request with { TotalBytes = request.Size ?? request.TotalBytes });
        }

        List<string> sourceUris = DownloadSourceParser.ParseLines(request.Url)
            .Where(DownloadSourceParser.IsLikelyDownloadSourceUri)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (sourceUris.Count == 0)
        {
            string message = Strings.Get("BrowserExtensionNoValidUrlMessage");
            StatusMessageRaised?.Invoke(this, new HostStatusMessageEventArgs(message, 2));
            return new BrowserExtensionAddResponse("error", null, message);
        }

        string downloadText = string.Join(Environment.NewLine, sourceUris) + Environment.NewLine;
        Dictionary<string, object>? options = request.ConnectProtocol && sourceUris.Count == 1 && DownloadCoordinator.IsHttpSource(sourceUris[0])
            ? GetBrowserRequestOptions(request)
            : null;

        if (!SettingsViewModel.AdvancedSettings.AutoSubmitFromExtension)
        {
            if (InteractiveExtensionAddRequested is not null)
            {
                return await InteractiveExtensionAddRequested.Invoke(
                    request,
                    downloadText,
                    request.Filename,
                    sourceUris.Count == 1 ? sourceUris[0] : null,
                    options);
            }

            return new BrowserExtensionAddResponse("error", null, "Interactive download dialog is unavailable.");
        }

        return await AddBrowserExtensionDownloadsAsync(sourceUris, request, options);
    }

    private async Task<BrowserExtensionAddResponse> HandleVerifiedBrowserDownloadAsync(BrowserExtensionAddRequest request)
    {
        string source = request.ConnectProtocol ? request.Url : request.FinalUrl ?? request.Url;
        if (!SupportsNextDownloadMethods || !DownloadCoordinator.IsHttpSource(source))
        {
            return new("error", null, "Verified HTTP handoff is unavailable.");
        }

        Dictionary<string, object> options = GetBrowserRequestOptions(request);
        JsonElement probe = await RpcClient.ProbeAsync(source, options);
        if (!DownloadCoordinator.IsFileProbe(probe, request.TotalBytes, request.Filename))
        {
            return new("error", null, "The server did not return the expected download.");
        }

        if (SupportsExpectedLengthOption && request.TotalBytes is > 0)
        {
            options["expected-length"] = request.TotalBytes.Value.ToString(CultureInfo.InvariantCulture);
        }

        if (SettingsViewModel.AdvancedSettings.AutoSubmitFromExtension)
        {
            return await AddBrowserExtensionDownloadsAsync(new[] { source }, request, options);
        }

        if (InteractiveExtensionAddRequested is not null)
        {
            return await InteractiveExtensionAddRequested.Invoke(
                request,
                source + Environment.NewLine,
                request.Filename,
                source,
                options);
        }

        return new("error", null, "Interactive download dialog is unavailable.");
    }

    private async Task<BrowserExtensionAddResponse> AddBrowserExtensionDownloadsAsync(
        IReadOnlyList<string> sourceUris,
        BrowserExtensionAddRequest request,
        Dictionary<string, object>? requestOptions = null)
    {
        Aria2EngineStartResult startResult = await EnsureAria2StartedAsync();
        if (!startResult.Started)
        {
            string message = startResult.TechnicalDetails;
            StatusMessageRaised?.Invoke(this, new HostStatusMessageEventArgs(message, 3));
            return new BrowserExtensionAddResponse("error", null, message);
        }

        DownloadSettings downloadSettings = SettingsViewModel.DownloadSettings;
        List<DownloadTask> addedTasks = [];
        try
        {
            foreach (string sourceUri in sourceUris)
            {
                DownloadTask task = await DownloadCoordinator.AddDownloadAsync(
                    sourceUri,
                    sourceUris.Count == 1 ? request.Filename ?? string.Empty : string.Empty,
                    downloadSettings.DownloadDirectory,
                    downloadSettings.SplitCount,
                    requestOptions is null ? request.Referer : null,
                    requestOptions is null ? request.Cookie : null,
                    requestOptions: requestOptions);
                RecordObservedTaskStatus(task);
                addedTasks.Add(task);
                ShowTaskAddedNotification(task);
            }

            StatusMessageRaised?.Invoke(this, new HostStatusMessageEventArgs(
                addedTasks.Count == 1
                    ? Strings.Get("BrowserExtensionTaskAddedMessage")
                    : Strings.Format("BrowserExtensionTasksAddedMessage", addedTasks.Count),
                1));
            await RefreshDownloadsAsync();
            return new BrowserExtensionAddResponse("submitted", addedTasks.Count == 1 ? addedTasks[0].Gid : null, null);
        }
        catch (Exception ex)
        {
            UserErrorPresentation presentation = UserErrorMessages.Create(UserErrorContext.BrowserExtensionAdd, ex);
            StatusMessageRaised?.Invoke(this, new HostStatusMessageEventArgs(presentation.Message, 3, presentation.TechnicalDetails));
            return addedTasks.Count == 1 && (request.VerifiedHandoff || request.ConnectProtocol)
                ? new BrowserExtensionAddResponse("submitted", addedTasks[0].Gid, null)
                : new BrowserExtensionAddResponse("error", null, presentation.Message);
        }
    }

    private BrowserExtensionVersionResponse GetBrowserExtensionVersion() =>
        new(GetAppVersionText(), EngineHost.IsRunning ? "running" : "stopped", SupportsNextDownloadMethods);

    public bool SupportsNextDownloadMethods =>
        EngineHost.IsRunning &&
        EngineHost.EngineVariant.StartsWith("aria2-next", StringComparison.OrdinalIgnoreCase) &&
        Version.TryParse(EngineHost.EngineVersion, out Version? version) && version >= new Version(3, 1, 2);

    public bool SupportsExpectedLengthOption =>
        EngineHost.IsRunning &&
        EngineHost.EngineVariant.StartsWith("aria2-next", StringComparison.OrdinalIgnoreCase) &&
        Version.TryParse(EngineHost.EngineVersion, out Version? version) && version >= new Version(3, 1, 4);

    private static Dictionary<string, object> GetBrowserRequestOptions(BrowserExtensionAddRequest request)
    {
        Dictionary<string, object> options = new() { ["media"] = "file" };
        if (!string.IsNullOrWhiteSpace(request.Referer) && !request.Referer.Any(char.IsControl))
        {
            options["referer"] = request.Referer;
        }

        if (!string.IsNullOrWhiteSpace(request.UserAgent) && !request.UserAgent.Any(char.IsControl))
        {
            options["user-agent"] = request.UserAgent;
        }

        string[] allowedHeaders = ["Accept", "Accept-Language", "Accept-Encoding", "Sec-CH-UA",
            "Sec-CH-UA-Mobile", "Sec-CH-UA-Platform", "Sec-Fetch-Dest", "Sec-Fetch-Mode",
            "Sec-Fetch-Site", "Sec-Fetch-User", "Upgrade-Insecure-Requests", "DNT", "Origin"];
        List<string> headers = (request.RequestHeaders ?? [])
            .Where(header => header is not null && header.Value is not null && !header.Value.Any(char.IsControl) &&
                allowedHeaders.Contains(header.Name, StringComparer.OrdinalIgnoreCase))
            .Select(header => $"{header.Name}: {header.Value}")
            .ToList();
        if (!string.IsNullOrWhiteSpace(request.Cookie) && !request.Cookie.Any(char.IsControl))
        {
            headers.Add($"Cookie: {request.Cookie}");
        }

        if (headers.Count > 0)
        {
            options["header"] = headers.ToArray();
        }

        return options;
    }

    // ── Helpers ──

    private static string ToExtensionTaskStatus(string status) => status.ToLowerInvariant() switch
    {
        "downloading" or "seeding" or "sharing" => "active",
        "completed" => "complete",
        string value => value
    };

    private static bool IsRunningDownloadTask(DownloadTask task) =>
        task.Status.Contains("download", StringComparison.OrdinalIgnoreCase) ||
        task.Status.Contains("seed", StringComparison.OrdinalIgnoreCase) ||
        task.Status.Contains("shar", StringComparison.OrdinalIgnoreCase);

    private static bool IsDownloadingTask(DownloadTask task) =>
        task.Status.Contains("download", StringComparison.OrdinalIgnoreCase);

    private static bool IsActiveTransferTask(DownloadTask task) =>
        task.Status.Contains("download", StringComparison.OrdinalIgnoreCase) ||
        task.Status.Contains("waiting", StringComparison.OrdinalIgnoreCase);

    private static bool IsWaitingTask(DownloadTask task) =>
        task.Status.Contains("waiting", StringComparison.OrdinalIgnoreCase);

    private static bool IsPausedTask(DownloadTask task) =>
        task.Status.Contains("paused", StringComparison.OrdinalIgnoreCase);

    private static bool IsCompletedTask(DownloadTask task) => IsCompletedTaskStatus(task.Status);

    private static bool IsCompletedTaskStatus(string status) =>
        status.Contains("complete", StringComparison.OrdinalIgnoreCase);

    private static bool IsErrorTaskStatus(string status) =>
        status.Contains("error", StringComparison.OrdinalIgnoreCase) ||
        status.Contains("fail", StringComparison.OrdinalIgnoreCase);

    private static bool IsTaskDownloadContentCompleted(DownloadTask task) =>
        IsCompletedTask(task) ||
        task.Status.Contains("seed", StringComparison.OrdinalIgnoreCase) ||
        task.Status.Contains("shar", StringComparison.OrdinalIgnoreCase);

    private bool IsAutoDownloadedMetadataTask(DownloadTask task) =>
        task.IsMetadataTransfer &&
        SettingsViewModel.BitTorrentSettings.IsEnabled &&
        SettingsViewModel.BitTorrentSettings.AutoDownloadContent;

    private bool ShouldShowTaskCompletedAfterSeedingNotification(DownloadTask task)
    {
        if (!task.IsPeerTransfer || task.IsMetadataTransfer || task.IsEd2kTransfer)
        {
            return false;
        }

        BitTorrentSettings settings = SettingsViewModel.BitTorrentSettings;
        return settings.IsEnabled &&
            (settings.KeepSeeding || settings.SeedRatio > 0 || settings.SeedTimeMinutes > 0);
    }

    private string? ResolveNotificationFilePath(TaskNotificationInvokedEventArgs args)
    {
        if (!string.IsNullOrWhiteSpace(args.Gid) &&
            Tasks.FirstOrDefault(task => task.Gid.Equals(args.Gid, StringComparison.OrdinalIgnoreCase)) is DownloadTask task)
        {
            if (!string.IsNullOrWhiteSpace(task.LocalFilePath))
            {
                return task.LocalFilePath;
            }
        }

        return args.FilePath;
    }

    private string? ResolveNotificationFolderPath(TaskNotificationInvokedEventArgs args, string? resolvedFilePath)
    {
        if (!string.IsNullOrWhiteSpace(args.Gid) &&
            Tasks.FirstOrDefault(task => task.Gid.Equals(args.Gid, StringComparison.OrdinalIgnoreCase)) is DownloadTask task)
        {
            string folder = ResolveTaskFolderPath(task);
            if (!string.IsNullOrWhiteSpace(folder))
            {
                return folder;
            }
        }

        if (!string.IsNullOrWhiteSpace(resolvedFilePath))
        {
            if (Directory.Exists(resolvedFilePath))
            {
                return resolvedFilePath;
            }

            string? dir = Path.GetDirectoryName(resolvedFilePath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                return dir;
            }
        }

        return args.FolderPath;
    }

    private static string ResolveTaskFolderPath(DownloadTask task)
    {
        if (!string.IsNullOrWhiteSpace(task.LocalFilePath))
        {
            if (Directory.Exists(task.LocalFilePath))
            {
                return task.LocalFilePath;
            }

            string? dir = Path.GetDirectoryName(task.LocalFilePath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                return dir;
            }
        }

        return task.SaveDirectory;
    }

    private static void OpenShellTarget(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            AppLogger.Warning("Shell", $"Failed to open '{path}': {ex.Message}");
        }
    }

    public static string ResolveAssetPath(params string[] segments)
    {
        string path = Path.Combine(AppContext.BaseDirectory, Path.Combine(segments));
        if (File.Exists(path))
        {
            return path;
        }

        return Path.Combine(Directory.GetCurrentDirectory(), Path.Combine(segments));
    }

    public static string GetAppVersionText()
    {
        try
        {
            Windows.ApplicationModel.PackageVersion version = Windows.ApplicationModel.Package.Current.Id.Version;
            return $"{version.Major}.{version.Minor}.{version.Build}";
        }
        catch
        {
            Version? assemblyVersion = typeof(AppRuntimeHost).Assembly.GetName().Version;
            return assemblyVersion is null
                ? "1.0.0"
                : $"{assemblyVersion.Major}.{assemblyVersion.Minor}.{assemblyVersion.Build}";
        }
    }
}
