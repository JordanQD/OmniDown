using CommunityToolkit.WinUI.Animations;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using OmniDown.Models;
using OmniDown.Models.Settings;
using OmniDown.Services.Downloads;
using OmniDown.Services.Engine;
using OmniDown.Services.Localization;
using OmniDown.Services.Logging;
using OmniDown.Services.Shell;
using OmniDown.Services.Storage;
using OmniDown.Services.Widgets;
using OmniDown.ViewModels;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;

namespace OmniDown
{
    public sealed partial class MainWindow
    {
        private void ApplyTaskFilter(string tag)
        {
            string query = GetSearchQuery();
            IEnumerable<DownloadTask> statusFilteredTasks = tag switch
            {
                "Downloading" => Tasks.Where(IsRunningDownloadTask),
                "Waiting" => Tasks.Where(IsWaitingTask),
                "Paused" => Tasks.Where(IsPausedTask),
                "Completed" => Tasks.Where(IsCompletedTask),
                "Issues" => Tasks.Where(IsIssueTask),
                _ => Tasks
            };

            List<DownloadTask> filteredTasks = statusFilteredTasks
                .Where(task => IsTaskCategoryMatch(task, _currentTaskCategoryFilter))
                .Where(task => IsTaskSearchMatch(task, query))
                .ToList();

            List<DownloadTask> sortedTasks = SortTasks(filteredTasks).ToList();
            bool visibleListChanged = SyncVisibleTasks(sortedTasks);
            if (visibleListChanged)
            {
                HashSet<string> selectedGids = GetSelectedTasks()
                    .Select(task => task.Gid)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                RestoreSelection(selectedGids);
            }

            UpdateSelectionCommands();
            UpdateTaskDetailsPane();
            UpdateStatusBar();
        }

        private async System.Threading.Tasks.Task<Aria2EngineStartResult> EnsureAria2StartedAsync()
        {
            Aria2EngineStartResult result = await _host.EnsureAria2StartedAsync();
            if (result.Started)
            {
                _runningAriaSettingsSignature = CreateAriaRestartSettingsSignature();
                UpdateAriaRestartNotification();
            }
            else
            {
                UpdateDebugStatus();
            }

            return result;
        }

        private System.Threading.Tasks.Task SaveAriaSessionIfRunningAsync()
        {
            return _host.SaveAriaSessionIfRunningAsync();
        }

        private System.Threading.Tasks.Task RefreshDownloadsAsync()
        {
            return _host.RefreshDownloadsAsync();
        }

        private void Host_SnapshotUpdated(object? sender, DownloadSnapshot snapshot)
        {
            if (_isHiddenToTray)
            {
                return;
            }

            ApplyTaskFilter(_currentTaskFilter);
            TaskDetailsPane?.RefreshTransferDetails();
            UpdateDashboard();
            UpdateGlobalSpeeds(snapshot.DownloadSpeed, snapshot.UploadSpeed);
            UpdateTaskbarProgressFromTasks();
            UpdateAriaStatus();
        }

        private void Host_RefreshFailed(object? sender, Exception ex)
        {
            if (!_isHiddenToTray)
            {
                UpdateDebugStatus();
                ShowUserErrorOnce(UserErrorContext.RpcRefresh, ex, InfoBarSeverity.Warning);
            }
        }

        private void Host_EngineStateChanged(object? sender, EventArgs e)
        {
            if (!_isHiddenToTray)
            {
                if (!_aria2EngineHost.IsRunning)
                {
                    UpdateGlobalSpeeds(0, 0);
                    _taskbarProgress.Clear();
                }

                UpdateAriaStatus();
            }
        }

        private void Host_StatusMessageRaised(object? sender, Services.Host.HostStatusMessageEventArgs e)
        {
            InfoBarSeverity severity = e.Severity switch
            {
                1 => InfoBarSeverity.Success,
                2 => InfoBarSeverity.Warning,
                3 => InfoBarSeverity.Error,
                _ => InfoBarSeverity.Informational
            };
            ShowMessage(e.Message, severity, e.TechnicalDetails);
        }

        private void TaskDetailsButton_Click(object sender, RoutedEventArgs e)
        {
            _isTaskDetailsPaneOpen = !_isTaskDetailsPaneOpen;
            UpdateTaskDetailsPaneVisibility();
            UpdateTaskDetailsPane();
        }

        private void TaskDetailsCloseButton_Click(object sender, RoutedEventArgs e)
        {
            _isTaskDetailsPaneOpen = false;
            UpdateTaskDetailsPaneVisibility();
        }

        private void UpdateTaskDetailsPaneVisibility()
        {
            if (TaskDetailsPane is null)
            {
                return;
            }

            bool canShow = _isTaskDetailsPaneOpen && _currentTaskFilter != "Settings";
            TaskDetailsHostColumn.Width = canShow ? new GridLength(360) : new GridLength(0);
            TaskDetailsPane.Visibility = canShow ? Visibility.Visible : Visibility.Collapsed;
            TaskDetailsPane.RefreshTransferDetails();
        }

        private void UpdateTaskDetailsPane()
        {
            if (TaskDetailsPane is null)
            {
                return;
            }

            UpdateTaskDetailsPaneOverviewState();

            List<DownloadTask> selectedTasks = GetSelectedTasks();
            if (selectedTasks.Count != 1)
            {
                TaskDetailsPane.SelectedTaskCount = selectedTasks.Count;
                TaskDetailsPane.SelectedTask = null;
                TaskDetailsPane.UpdateSelectedTaskSpeedLimitState(false, 0, false, 0);
                return;
            }

            TaskDetailsPane.SelectedTaskCount = selectedTasks.Count;
            TaskDetailsPane.SelectedTask = selectedTasks[0];
            _ = RefreshTaskDetailsSpeedLimitStateAsync(selectedTasks[0]);
        }

        private async Task RefreshTaskDetailsSpeedLimitStateAsync(DownloadTask task)
        {
            if (TaskDetailsPane is null ||
                string.IsNullOrWhiteSpace(task.Gid) ||
                !_aria2EngineHost.IsRunning)
            {
                TaskDetailsPane?.UpdateSelectedTaskSpeedLimitState(false, 0, false, 0);
                return;
            }

            int requestId = ++_taskDetailsSpeedLimitRequestId;
            long downloadLimit = 0;
            long uploadLimit = 0;

            try
            {
                Dictionary<string, string> options = await _downloadCoordinator.GetTaskOptionsAsync(task.Gid);
                if (options.TryGetValue("max-download-limit", out string? downloadValue))
                {
                    downloadLimit = ParseAria2SpeedLimit(downloadValue);
                }

                if (options.TryGetValue("max-upload-limit", out string? uploadValue))
                {
                    uploadLimit = ParseAria2SpeedLimit(uploadValue);
                }
            }
            catch
            {
                downloadLimit = 0;
                uploadLimit = 0;
            }

            if (requestId != _taskDetailsSpeedLimitRequestId ||
                TaskDetailsPane?.SelectedTask != task)
            {
                return;
            }

            TaskDetailsPane.UpdateSelectedTaskSpeedLimitState(downloadLimit > 0, downloadLimit, uploadLimit > 0, uploadLimit);
        }

        private void UpdateTaskDetailsPaneOverviewState()
        {
            if (TaskDetailsPane is null)
            {
                return;
            }

            TaskDetailsPane.UpdateOverviewState(
                _visibleTasks.Count,
                _visibleTasks.Count(IsActiveTransferTask),
                _visibleTasks.Count(IsPausedTask),
                _visibleTasks.Count(IsIssueTask),
                _currentGlobalDownloadSpeed,
                _currentGlobalUploadSpeed,
                _isDownloadSpeedLimitEnabled,
                _downloadLimitBytesPerSecond,
                _isUploadSpeedLimitEnabled,
                _uploadLimitBytesPerSecond,
                IsPreviewMode || _aria2EngineHost.IsRunning,
                IsPreviewMode ? "aria2-next 3.1.5 (Preview)" : _aria2EngineHost.EngineVariant,
                IsPreviewMode ? Environment.ProcessId : _aria2EngineHost.ProcessId,
                IsPreviewMode ? "http://127.0.0.1:16801/jsonrpc" : _aria2RpcClient.Endpoint,
                IsPreviewMode ? "Preview simulation active" : _aria2EngineHost.DiagnosticText);
        }

        private void UpdateDashboard()
        {
            bool isTransferPage = _currentTaskFilter == "Downloading";
            string totalLabel = isTransferPage ? Strings.Get("DownloadingPageTitle") : Strings.Get("TotalMetricLabel.Text");
            if (TotalMetricLabelText.Text != totalLabel) TotalMetricLabelText.Text = totalLabel;
            string activeLabel = Strings.Get("ActiveMetricLabel.Text");
            if (ActiveMetricLabelText.Text != activeLabel) ActiveMetricLabelText.Text = activeLabel;
            string pausedLabel = Strings.Get("PausedMetricLabel");
            if (PausedMetricLabelText.Text != pausedLabel) PausedMetricLabelText.Text = pausedLabel;
            string completedLabel = Strings.Get("DownloadSpeedMetricLabel.Text");
            if (CompletedMetricLabelText.Text != completedLabel) CompletedMetricLabelText.Text = completedLabel;
            string issueLabel = Strings.Get("Aria2MetricLabel.Text");
            if (IssueMetricLabelText.Text != issueLabel) IssueMetricLabelText.Text = issueLabel;

            int runningCount = 0;
            int activeCount = 0;
            int pausedCount = 0;
            int completedCount = 0;
            int issueCount = 0;
            foreach (DownloadTask task in Tasks)
            {
                if (isTransferPage && IsRunningDownloadTask(task)) runningCount++;
                if (IsActiveTransferTask(task)) activeCount++;
                if (IsPausedTask(task)) pausedCount++;
                if (IsCompletedTask(task)) completedCount++;
                if (IsIssueTask(task)) issueCount++;
            }

            string totalStr = (isTransferPage ? runningCount : Tasks.Count).ToString(CultureInfo.InvariantCulture);
            string activeStr = activeCount.ToString(CultureInfo.InvariantCulture);
            string pausedStr = pausedCount.ToString(CultureInfo.InvariantCulture);
            string completedStr = completedCount.ToString(CultureInfo.InvariantCulture);
            string issueStr = issueCount.ToString(CultureInfo.InvariantCulture);

            if (TotalTasksText.Text != totalStr) TotalTasksText.Text = totalStr;
            if (ActiveTasksText.Text != activeStr) ActiveTasksText.Text = activeStr;
            if (PausedTasksText.Text != pausedStr) PausedTasksText.Text = pausedStr;
            if (CompletedTasksText.Text != completedStr) CompletedTasksText.Text = completedStr;
            if (IssueTasksText.Text != issueStr) IssueTasksText.Text = issueStr;
        }

        private void UpdateGlobalSpeeds(long downloadSpeed, long uploadSpeed)
        {
            _currentGlobalDownloadSpeed = Math.Max(downloadSpeed, 0);
            _currentGlobalUploadSpeed = Math.Max(uploadSpeed, 0);

            _downloadsViewModel.SetGlobalSpeeds(downloadSpeed, uploadSpeed);

            UpdateTaskDetailsPaneOverviewState();
        }

        private void UpdateGlobalSpeedsFromTasks()
        {
            UpdateGlobalSpeeds(
                Tasks.Sum(task => task.DownloadSpeed),
                Tasks.Sum(task => task.UploadSpeed));
        }

        private void UpdateStatusBar()
        {
            if (StatusBarItemCountText is null)
            {
                return;
            }

            bool isSettings = _currentTaskFilter == "Settings";
            StatusBarPanel.Visibility = isSettings ? Visibility.Collapsed : Visibility.Visible;
            if (isSettings)
            {
                return;
            }

            int selectedItemCount = GetSelectedTasks().Count;
            _downloadsViewModel.UpdateStatusBar(_visibleTasks.Count, selectedItemCount, _currentTaskFilter);
            UpdateTaskDetailsPaneOverviewState();
        }

        private static string FormatStatusBarItemCount(int itemCount)
        {
            return Strings.Format("StatusBarItemCountText", itemCount);
        }

        private static string FormatStatusBarSelectedItemCount(int itemCount)
        {
            return Strings.Format("StatusBarSelectedItemCountText", itemCount);
        }

        private void HideToTray()
        {
            _isHiddenToTray = true;
            _host.IsMainWindowVisible = false;
            _taskbarProgress.Clear();
            WindowVisibilityService.Hide(_windowHandle);
            ScheduleTrayMemoryTrim();
        }

        private void ShowFromTray()
        {
            CancelTrayMemoryTrim();
            bool wasHidden = _isHiddenToTray;
            _isHiddenToTray = false;
            _host.IsMainWindowVisible = true;
            WindowVisibilityService.ShowAndActivate(_windowHandle);
            if (wasHidden)
            {
                ApplyTaskFilter(_currentTaskFilter);
                UpdateDashboard();
                UpdateAriaStatus();
                _ = RefreshDownloadsAsync();
            }
        }

        private void ScheduleTrayMemoryTrim()
        {
            CancelTrayMemoryTrim();
            string policy = ResolveBenchmarkMemoryPolicy();
            if (string.Equals(policy, "no-trim", StringComparison.Ordinal))
            {
                return;
            }

            CancellationTokenSource cts = new();
            _trayMemoryTrimCts = cts;
            CancellationToken token = cts.Token;

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(2.5), token);
                    if (token.IsCancellationRequested || !_isHiddenToTray)
                    {
                        return;
                    }

                    if (string.Equals(policy, "gc-only", StringComparison.Ordinal))
                    {
                        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                        GC.WaitForPendingFinalizers();
                        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                        return;
                    }

                    // Default Policy (Plan 1): gentle non-blocking GC after 2.5s;
                    // defer Working Set Trim until the app has remained hidden in tray for 30s total.
                    GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false);

                    await Task.Delay(TimeSpan.FromSeconds(27.5), token);
                    if (token.IsCancellationRequested || !_isHiddenToTray)
                    {
                        return;
                    }

                    WindowVisibilityService.TrimWorkingSet();
                }
                catch (OperationCanceledException)
                {
                }
                catch
                {
                }
            }, token);
        }

        private void CancelTrayMemoryTrim()
        {
            CancellationTokenSource? cts = _trayMemoryTrimCts;
            _trayMemoryTrimCts = null;
            if (cts is null)
            {
                return;
            }

            try
            {
                cts.Cancel();
            }
            finally
            {
                cts.Dispose();
            }
        }

        internal void RequestExit()
        {
            _isExitRequested = true;
            Close();
        }

        private void PurgeCompletedTasksFromCacheFile()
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
                File.WriteAllText(cachePath, JsonSerializer.Serialize(filtered, new JsonSerializerOptions
                {
                    WriteIndented = true
                }));
            }
            catch (Exception ex)
            {
                AppLogger.Warning("Startup", $"PurgeCompletedTasksFromCacheFile failed: {ex.Message}");
            }
        }

        private async Task PrepareDownloadsForShutdownAsync()
        {
            await _host.PrepareDownloadsForShutdownAsync();
        }

        private async Task<bool?> AskCloseBehaviorAsync()
        {
            if (_isClosePromptOpen)
            {
                return null;
            }

            _isClosePromptOpen = true;
            try
            {
                ContentDialog dialog = new()
                {
                    XamlRoot = Content.XamlRoot,
                    Title = Strings.Get("CloseBehaviorDialogTitle"),
                    Content = Strings.Get("CloseBehaviorDialogContent"),
                    PrimaryButtonText = Strings.Get("CloseBehaviorMinimizeButtonText"),
                    SecondaryButtonText = Strings.Get("CloseBehaviorExitButtonText"),
                    CloseButtonText = Strings.Get("CancelButtonText"),
                    DefaultButton = ContentDialogButton.Primary
                };

                ContentDialogResult result = await dialog.ShowAsync();
                return result switch
                {
                    ContentDialogResult.Primary => true,
                    ContentDialogResult.Secondary => false,
                    _ => null
                };
            }
            finally
            {
                _isClosePromptOpen = false;
            }
        }

        private void UpdateTaskbarProgressFromTasks()
        {
            if (!_settingsPageViewModel.GeneralSettings.ShowTaskbarProgress)
            {
                _taskbarProgress.Clear();
                return;
            }

            DownloadTask[] activeTasks = Tasks
                .Where(task => task.Status.Contains("download", StringComparison.OrdinalIgnoreCase))
                .ToArray();

            if (activeTasks.Length == 0)
            {
                _taskbarProgress.Clear();
                return;
            }

            long totalLength = activeTasks
                .Where(task => task.TotalLength > 0)
                .Sum(task => task.TotalLength);
            long completedLength = activeTasks
                .Where(task => task.CompletedLength > 0)
                .Sum(task => task.CompletedLength);

            double progress = totalLength > 0
                ? Math.Clamp(completedLength / (double)totalLength, 0, 1)
                : 0;

            _taskbarProgress.SetProgress(progress);
        }

        private void UpdateSystemSleepOverride()
        {
            _host.UpdateSystemSleepOverride();
        }

        private void UpdateGlobalSpeedLimitText()
        {
            _downloadsViewModel.UpdateSpeedLimits(
                _isDownloadSpeedLimitEnabled, _isUploadSpeedLimitEnabled,
                _downloadLimitBytesPerSecond, _uploadLimitBytesPerSecond);
            UpdateTaskDetailsPaneOverviewState();
        }

        private void StatusBarSpeedButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement placementTarget)
            {
                PrepareGlobalSpeedLimitFlyout();
                SpeedLimitButton.Flyout?.ShowAt(placementTarget);
            }
        }

        private void SpeedLimitButton_Click(object sender, RoutedEventArgs e)
        {
            PrepareGlobalSpeedLimitFlyout();
        }

        private async void TaskDetailsPane_SpeedLimitApplyRequested(object? sender, SpeedLimitApplyRequestedEventArgs e)
        {
            if (e.Scope == SpeedLimitScope.Global)
            {
                await ApplyTaskDetailsGlobalSpeedLimitAsync(e);
                return;
            }

            await ApplyTaskDetailsTaskSpeedLimitAsync(e);
        }

        private async Task ApplyTaskDetailsGlobalSpeedLimitAsync(SpeedLimitApplyRequestedEventArgs args)
        {
            if (args.Direction == SpeedLimitDirection.Upload)
            {
                _isUploadSpeedLimitEnabled = args.IsEnabled;
                _uploadLimitBytesPerSecond = args.BytesPerSecond;
            }
            else
            {
                _isDownloadSpeedLimitEnabled = args.IsEnabled;
                _downloadLimitBytesPerSecond = args.BytesPerSecond;
            }

            Aria2EngineStartResult startResult = await EnsureAria2StartedAsync();
            if (!startResult.Started)
            {
                ShowEngineStartFailure(startResult);
                return;
            }

            try
            {
                await ApplyConfiguredSpeedLimitsAsync();
                SetSpeedLimitControlsFromBytes(
                    _isDownloadSpeedLimitEnabled,
                    _downloadLimitBytesPerSecond,
                    _isUploadSpeedLimitEnabled,
                    _uploadLimitBytesPerSecond);
                SaveSpeedLimitSettings();
                UpdateGlobalSpeedLimitText();
                ShowMessage(Strings.Get("SpeedLimitAppliedMessage"), InfoBarSeverity.Success);
            }
            catch (Exception ex)
            {
                ShowUserError(UserErrorContext.SpeedLimit, ex);
            }
        }

        private async Task ApplyTaskDetailsTaskSpeedLimitAsync(SpeedLimitApplyRequestedEventArgs args)
        {
            DownloadTask? task = TaskDetailsPane?.SelectedTask;
            if (task is null || string.IsNullOrWhiteSpace(task.Gid))
            {
                ShowMessage(Strings.Get("TaskSpeedLimitNoTaskMessage"), InfoBarSeverity.Warning);
                return;
            }

            Aria2EngineStartResult startResult = await EnsureAria2StartedAsync();
            if (!startResult.Started)
            {
                ShowEngineStartFailure(startResult);
                return;
            }

            try
            {
                if (args.Direction == SpeedLimitDirection.Upload)
                {
                    await _downloadCoordinator.SetTaskUploadSpeedLimitAsync(task.Gid, args.BytesPerSecond);
                }
                else
                {
                    await _downloadCoordinator.SetTaskDownloadSpeedLimitAsync(task.Gid, args.BytesPerSecond);
                }

                await RefreshTaskDetailsSpeedLimitStateAsync(task);
                ShowMessage(Strings.Get("TaskSpeedLimitAppliedMessage"), InfoBarSeverity.Success);
            }
            catch (Exception ex)
            {
                ShowUserError(UserErrorContext.TaskSpeedLimit, ex);
            }
        }

        private void UpdateAriaStatus()
        {
            if (_appSettingsPage?.IsSectionLoaded("Advanced") == true)
            {
                bool isRunning = _aria2EngineHost.IsRunning;
                string status = isRunning
                    ? Strings.Format("AriaRunningStatus", _aria2EngineHost.ProcessId ?? 0)
                    : Strings.Get("AriaStoppedStatus");

                SettingsAriaStatusText.Text = status;
                EngineVersionText.Text = string.IsNullOrEmpty(_aria2EngineHost.EngineVariant)
                    ? "未检测"
                    : _aria2EngineHost.EngineVariant;
                if (AriaStartStopIcon is not null)
                {
                    AriaStartStopIcon.Glyph = isRunning ? "\uE769" : "\uE768";
                }

                if (AriaStartStopButton is not null)
                {
                    ToolTipService.SetToolTip(AriaStartStopButton, isRunning ? "停止" : "启动");
                }

                if (AriaRestartButton is not null)
                {
                    AriaRestartButton.IsEnabled = isRunning;
                }
            }

            UpdateTaskDetailsPaneOverviewState();
            UpdateDebugStatus();
        }

        private void ShowMessage(string message, InfoBarSeverity severity, string? technicalDetails = null)
        {
            _lastStatusMessage = message;
            _lastStatusTechnicalDetails = technicalDetails ?? string.Empty;
            _statusMessages.Insert(0, new AppStatusMessage(
                message,
                FormatStatusMessageDetail(DateTimeOffset.Now),
                GetSeverityText(severity),
                GetSeverityGlyph(severity),
                GetSeverityBrush(severity)));
            _downloadsPage?.SetNotificationUnread(true);
            StatusToastInfoBar.Title = GetSeverityText(severity);
            StatusToastInfoBar.Message = message;
            StatusToastInfoBar.Severity = severity;
            _statusToastActionRestartsAria = false;
            _statusToastCustomAction = null;
            StatusToastActionIcon.Glyph = "\uE8C8";
            StatusToastActionText.Text = string.IsNullOrWhiteSpace(_lastStatusTechnicalDetails)
                ? Strings.Get("StatusToastCopyButtonLabel.Text")
                : Strings.Get("StatusToastCopyTechnicalDetailsButtonLabel");
            StatusToastActionButton.Visibility = IsCopyableStatusMessage(severity) ? Visibility.Visible : Visibility.Collapsed;
            AppLogger.Write(ToLogLevel(severity), "UI", message);
            if (!string.IsNullOrWhiteSpace(_lastStatusTechnicalDetails))
            {
                AppLogger.Write(ToLogLevel(severity), "UI.Technical", _lastStatusTechnicalDetails);
            }
            _statusMessageTimer.Stop();
            _statusMessageTimer.Interval = severity switch
            {
                InfoBarSeverity.Error => TimeSpan.FromSeconds(8),
                InfoBarSeverity.Warning => TimeSpan.FromSeconds(6),
                _ => TimeSpan.FromSeconds(3)
            };
            _statusMessageTimer.Start();
            AnimateInfoBarShow();
        }

        private void ShowActionableToast(string message, string actionLabel, Action onAction, string glyph = "\uE895")
        {
            if (_downloadsPage is null)
            {
                return;
            }

            _lastStatusMessage = message;
            _lastStatusTechnicalDetails = string.Empty;
            _statusMessages.Insert(0, new AppStatusMessage(
                message,
                FormatStatusMessageDetail(DateTimeOffset.Now),
                GetSeverityText(InfoBarSeverity.Informational),
                GetSeverityGlyph(InfoBarSeverity.Informational),
                GetSeverityBrush(InfoBarSeverity.Informational)));
            _downloadsPage.SetNotificationUnread(true);

            StatusToastInfoBar.Title = GetSeverityText(InfoBarSeverity.Informational);
            StatusToastInfoBar.Message = message;
            StatusToastInfoBar.Severity = InfoBarSeverity.Informational;
            _statusToastActionRestartsAria = false;
            _statusToastCustomAction = onAction;
            StatusToastActionIcon.Glyph = glyph;
            StatusToastActionText.Text = actionLabel;
            StatusToastActionButton.Visibility = Visibility.Visible;

            _statusMessageTimer.Stop();
            _statusMessageTimer.Interval = TimeSpan.FromSeconds(8);
            _statusMessageTimer.Start();
            AnimateInfoBarShow();
        }

        private void ShowMessageOnce(string message, InfoBarSeverity severity)
        {
            if (message.Equals(_lastStatusMessage, StringComparison.Ordinal))
            {
                return;
            }

            ShowMessage(message, severity);
        }

        private void ShowUserError(
            UserErrorContext context,
            Exception exception,
            InfoBarSeverity severity = InfoBarSeverity.Error)
        {
            UserErrorPresentation presentation = UserErrorMessages.Create(context, exception);
            ShowMessage(presentation.Message, severity, presentation.TechnicalDetails);
        }

        private void ShowUserError(
            UserErrorContext context,
            string? technicalDetails,
            InfoBarSeverity severity = InfoBarSeverity.Error)
        {
            UserErrorPresentation presentation = UserErrorMessages.Create(context, technicalDetails);
            ShowMessage(presentation.Message, severity, presentation.TechnicalDetails);
        }

        private void ShowUserErrorOnce(
            UserErrorContext context,
            Exception exception,
            InfoBarSeverity severity = InfoBarSeverity.Error)
        {
            UserErrorPresentation presentation = UserErrorMessages.Create(context, exception);
            if (presentation.Message.Equals(_lastStatusMessage, StringComparison.Ordinal))
            {
                return;
            }

            ShowMessage(presentation.Message, severity, presentation.TechnicalDetails);
        }

        private void ShowEngineStartFailure(
            Aria2EngineStartResult result,
            InfoBarSeverity severity = InfoBarSeverity.Error)
        {
            ShowMessage(GetEngineStartFailureMessage(result), severity, result.TechnicalDetails);
        }

        private static string GetEngineStartFailureMessage(Aria2EngineStartResult result)
        {
            if (result.ConflictPort is int port)
            {
                switch (result.FailureKind)
                {
                    case Aria2EngineStartFailureKind.RpcPortInUse:
                        return Strings.Format("AriaEngineRpcPortInUseMessage", port);
                    case Aria2EngineStartFailureKind.RpcPortReserved:
                        return Strings.Format("AriaEngineRpcPortReservedMessage", port);
                }
            }

            string resourceKey = result.FailureKind switch
            {
                Aria2EngineStartFailureKind.ExecutableNotFound => "AriaEngineExecutableNotFoundMessage",
                Aria2EngineStartFailureKind.PortConflict => "AriaEnginePortConflictMessage",
                Aria2EngineStartFailureKind.PortReserved => "AriaEnginePortReservedMessage",
                Aria2EngineStartFailureKind.RpcPortInUse => "AriaEngineRpcPortNotReadyMessage",
                Aria2EngineStartFailureKind.RpcPortReserved => "AriaEngineRpcPortNotReadyMessage",
                Aria2EngineStartFailureKind.RpcPortNotReady => "AriaEngineRpcPortNotReadyMessage",
                Aria2EngineStartFailureKind.RpcUnavailable => "AriaEngineRpcUnavailableMessage",
                _ => "AriaEngineStartFailedMessage"
            };

            return Strings.Get(resourceKey);
        }

        private void AnimateInfoBarShow()
        {
            _isHiding = false;
            StatusToastInfoBar.Visibility = Visibility.Visible;
            StatusToastInfoBar.IsOpen = true;

            AnimationBuilder.Create()
                .Opacity(to: 1, from: 0,
                    duration: TimeSpan.FromMilliseconds(250),
                    easingType: EasingType.Cubic, easingMode: EasingMode.EaseOut)
                .Translation(Axis.Y, to: 0, from: 30,
                    duration: TimeSpan.FromMilliseconds(300),
                    easingType: EasingType.Cubic, easingMode: EasingMode.EaseOut)
                .Start(StatusToastInfoBar);
        }

        private void AnimateInfoBarHide()
        {
            if (_isHiding || !StatusToastInfoBar.IsOpen)
                return;
            _isHiding = true;

            AnimationBuilder.Create()
                .Opacity(to: 0, from: 1,
                    duration: TimeSpan.FromMilliseconds(150),
                    easingType: EasingType.Cubic, easingMode: EasingMode.EaseIn)
                .Translation(Axis.Y, to: 20, from: 0,
                    duration: TimeSpan.FromMilliseconds(150),
                    easingType: EasingType.Cubic, easingMode: EasingMode.EaseIn)
                .Start(StatusToastInfoBar, () =>
                {
                    if (!_isHiding) return;
                    StatusToastInfoBar.IsOpen = false;
                    StatusToastInfoBar.Visibility = Visibility.Collapsed;
                    StatusToastActionButton.Visibility = Visibility.Collapsed;
                    _statusToastActionRestartsAria = false;
                    _statusToastCustomAction = null;
                    _isHiding = false;
                });
        }

        private void StatusMessageTimer_Tick(object? sender, object e)
        {
            _statusMessageTimer.Stop();
            AnimateInfoBarHide();
        }

        private void StatusToastInfoBar_Closed(InfoBar sender, InfoBarClosedEventArgs args)
        {
            _isHiding = false;
            StatusToastInfoBar.Visibility = Visibility.Collapsed;
            StatusToastActionButton.Visibility = Visibility.Collapsed;
            _statusToastActionRestartsAria = false;
            _statusToastCustomAction = null;
        }

        private async void StatusToastActionButton_Click(object sender, RoutedEventArgs e)
        {
            if (_statusToastCustomAction is Action customAction)
            {
                _statusToastCustomAction = null;
                _statusMessageTimer.Stop();
                AnimateInfoBarHide();
                customAction();
                return;
            }

            if (_statusToastActionRestartsAria)
            {
                _statusToastActionRestartsAria = false;
                AnimateInfoBarHide();
                await StopAriaAsync(showMessage: false);
                await StartAriaAsync();
                return;
            }

            DataPackage package = new()
            {
                RequestedOperation = DataPackageOperation.Copy
            };
            package.SetText(string.IsNullOrWhiteSpace(_lastStatusTechnicalDetails)
                ? StatusToastInfoBar.Message
                : $"{StatusToastInfoBar.Message}{Environment.NewLine}{Environment.NewLine}" +
                    $"{Strings.Get("TechnicalDetailsLabel")}:{Environment.NewLine}{_lastStatusTechnicalDetails}");
            Clipboard.SetContent(package);
        }

        private static string FormatStatusMessageDetail(DateTimeOffset timestamp)
        {
            return timestamp.ToString("HH:mm:ss", CultureInfo.CurrentCulture);
        }

        private static string GetSeverityText(InfoBarSeverity severity)
        {
            return severity switch
            {
                InfoBarSeverity.Success => Strings.Get("NotificationSeveritySuccess"),
                InfoBarSeverity.Warning => Strings.Get("NotificationSeverityWarning"),
                InfoBarSeverity.Error => Strings.Get("NotificationSeverityError"),
                _ => Strings.Get("NotificationSeverityInfo")
            };
        }

        private static bool IsCopyableStatusMessage(InfoBarSeverity severity)
        {
            return severity is InfoBarSeverity.Warning or InfoBarSeverity.Error;
        }

        private static string GetSeverityGlyph(InfoBarSeverity severity)
        {
            return severity switch
            {
                InfoBarSeverity.Success => "\uE73E",
                InfoBarSeverity.Warning => "\uE7BA",
                InfoBarSeverity.Error => "\uEA39",
                _ => "\uE946"
            };
        }

        private static Brush GetSeverityBrush(InfoBarSeverity severity)
        {
            return severity switch
            {
                InfoBarSeverity.Success => GetResourceBrush("SystemFillColorSuccessBrush", new SolidColorBrush(Colors.ForestGreen)),
                InfoBarSeverity.Warning => GetResourceBrush("SystemFillColorCautionBrush", new SolidColorBrush(Colors.Goldenrod)),
                InfoBarSeverity.Error => GetResourceBrush("SystemFillColorCriticalBrush", new SolidColorBrush(Colors.Firebrick)),
                _ => GetResourceBrush("AccentFillColorDefaultBrush", new SolidColorBrush(Colors.DodgerBlue))
            };
        }

        private static Brush GetResourceBrush(string key, Brush fallback)
        {
            return Application.Current.Resources.TryGetValue(key, out object value) && value is Brush brush
                ? brush
                : fallback;
        }

        private void ShowTaskAddedNotification(DownloadTask task)
        {
            _host.ShowTaskAddedNotification(task);
        }

        private void ShowDownloadCompletedNotification(DownloadTask task)
        {
            if (_settingsPageViewModel.GeneralSettings.SystemNotificationsEnabled && _settingsPageViewModel.GeneralSettings.DownloadCompleteNotificationsEnabled)
            {
                _notifications.ShowDownloadCompleted(task);
            }
        }

        private void ShowTaskCompletedNotification(DownloadTask task)
        {
            if (_settingsPageViewModel.GeneralSettings.SystemNotificationsEnabled && _settingsPageViewModel.GeneralSettings.DownloadCompleteNotificationsEnabled)
            {
                _notifications.ShowTaskCompleted(task);
            }
        }

        private bool IsAutoDownloadedMetadataTask(DownloadTask task)
        {
            return task.IsMetadataTransfer &&
                _settingsPageViewModel.BitTorrentSettings.IsEnabled &&
                _settingsPageViewModel.BitTorrentSettings.AutoDownloadContent;
        }

        private bool ShouldShowTaskCompletedAfterSeedingNotification(DownloadTask task)
        {
            if (!task.IsPeerTransfer || task.IsMetadataTransfer || task.IsEd2kTransfer)
            {
                return false;
            }

            BitTorrentSettings settings = _settingsPageViewModel.BitTorrentSettings;
            return settings.IsEnabled &&
                (settings.KeepSeeding || settings.SeedRatio > 0 || settings.SeedTimeMinutes > 0);
        }

        private void ShowDownloadFailedNotification(DownloadTask task)
        {
            if (_settingsPageViewModel.GeneralSettings.SystemNotificationsEnabled && _settingsPageViewModel.GeneralSettings.DownloadCompleteNotificationsEnabled)
            {
                _notifications.ShowDownloadFailed(task);
            }
        }

        private void SetTaskListLoading(bool isLoading)
        {
            _downloadsViewModel.IsLoading = isLoading;
            if (TasksLoadingPanel is null || TasksLoadingRing is null)
            {
                return;
            }

            TasksLoadingRing.IsActive = isLoading;
            TasksLoadingPanel.Visibility = isLoading ? Visibility.Visible : Visibility.Collapsed;
            TasksListView.Visibility = isLoading ? Visibility.Collapsed : Visibility.Visible;
        }

        private void UpdateDebugStatus()
        {
            if (DebugEngineText is null)
            {
                return;
            }

            string engineStatus = _aria2EngineHost.IsRunning
                ? Strings.Format("DebugAriaRunningStatus", _aria2EngineHost.ProcessId ?? 0)
                : Strings.Get("DebugAriaStoppedStatus");

            DebugEngineText.Text = engineStatus;
        }

        private static AppLogLevel ToLogLevel(InfoBarSeverity severity)
        {
            return severity switch
            {
                InfoBarSeverity.Error => AppLogLevel.Error,
                InfoBarSeverity.Warning => AppLogLevel.Warning,
                InfoBarSeverity.Success => AppLogLevel.Info,
                _ => AppLogLevel.Info
            };
        }
    }
}
