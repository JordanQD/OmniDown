using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OmniDown.Dialogs;
using OmniDown.Models;
using OmniDown.Services.Localization;
using OmniDown.Services.Preview;
using OmniDown.ViewModels;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace OmniDown;

public sealed partial class MainWindow
{
    private DispatcherTimer? _previewSimulationTimer;
    private Dictionary<string, PreviewSimulationState> _previewSimulationStates = new(StringComparer.OrdinalIgnoreCase);
    private int _previewTickCount;

    private bool IsPreviewMode => _host.IsPreviewMode;

    private async Task StartPreviewOnLaunchAsync()
    {
        try
        {
            Tasks.Clear();
            _statusMessages.Clear();

            string saveDir = _settingsPageViewModel.DownloadSettings.DownloadDirectory;
            (List<DownloadTask> tasks, Dictionary<string, PreviewSimulationState> states, List<PreviewNotificationSeed> notifications) =
                PreviewDataProvider.CreateDataset(saveDir);

            _previewSimulationStates = states;
            foreach (DownloadTask task in tasks)
            {
                Tasks.Add(task);
            }

            DateTimeOffset now = DateTimeOffset.Now;
            foreach (PreviewNotificationSeed seed in notifications)
            {
                _statusMessages.Add(new AppStatusMessage(
                    seed.Message,
                    FormatStatusMessageDetail(now - seed.Age),
                    GetSeverityText(seed.Severity),
                    GetSeverityGlyph(seed.Severity),
                    GetSeverityBrush(seed.Severity)));
            }

            if (_statusMessages.Count > 0)
            {
                _downloadsPage?.SetNotificationUnread(true);
            }

            ApplyTaskFilter(_currentTaskFilter);
            UpdateDashboard();
            UpdateGlobalSpeedsFromTasks();
            UpdateTaskbarProgressFromTasks();
            UpdateAriaStatus();
            UpdateTaskDetailsPane();

            StartPreviewSimulationTimer();
            await WaitForNextRenderAsync();
        }
        finally
        {
            SetTaskListLoading(false);
        }
    }

    private void StartPreviewSimulationTimer()
    {
        StopPreviewMode();
        _previewTickCount = 0;
        _previewSimulationTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _previewSimulationTimer.Tick += PreviewSimulationTimer_Tick;
        _previewSimulationTimer.Start();
    }

    private void StopPreviewMode()
    {
        if (_previewSimulationTimer is null)
        {
            return;
        }

        _previewSimulationTimer.Stop();
        _previewSimulationTimer.Tick -= PreviewSimulationTimer_Tick;
        _previewSimulationTimer = null;
    }

    private void PreviewSimulationTimer_Tick(object? sender, object e)
    {
        if (_isHiddenToTray)
        {
            return;
        }

        _previewTickCount++;
        long dlLimit = _isDownloadSpeedLimitEnabled ? _downloadLimitBytesPerSecond : 0;
        long ulLimit = _isUploadSpeedLimitEnabled ? _uploadLimitBytesPerSecond : 0;

        (long downSpeed, long upSpeed) = PreviewDataProvider.TickSimulation(
            Tasks,
            _previewSimulationStates,
            _previewTickCount,
            dlLimit,
            ulLimit);

        ApplyTaskFilter(_currentTaskFilter);
        TaskDetailsPane?.RefreshTransferDetails();
        UpdateDashboard();
        UpdateGlobalSpeeds(downSpeed, upSpeed);
        UpdateTaskbarProgressFromTasks();
    }

    private Task HandlePreviewPauseAsync(IReadOnlyList<DownloadTask> tasks)
    {
        foreach (DownloadTask task in tasks)
        {
            if (task.Status.Equals("Downloading", StringComparison.OrdinalIgnoreCase) ||
                task.Status.Equals("Waiting", StringComparison.OrdinalIgnoreCase))
            {
                task.Status = "Paused";
                task.DownloadSpeed = 0;
                task.UploadSpeed = 0;
            }
        }

        RefreshPreviewUiAfterAction();
        return Task.CompletedTask;
    }

    private Task HandlePreviewResumeAsync(IReadOnlyList<DownloadTask> tasks)
    {
        foreach (DownloadTask task in tasks)
        {
            if (task.IsPaused && !task.MediaSelectionPending)
            {
                task.Status = "Downloading";
                if (task.MediaIsLive)
                {
                    task.MediaState = "recording";
                }
            }
        }

        RefreshPreviewUiAfterAction();
        return Task.CompletedTask;
    }

    private Task HandlePreviewRecoverAsync(IReadOnlyList<DownloadTask> tasks)
    {
        foreach (DownloadTask task in tasks)
        {
            if (task.IsError)
            {
                task.ErrorCode = string.Empty;
                task.ErrorMessage = string.Empty;
                task.Status = "Downloading";
            }
        }

        RefreshPreviewUiAfterAction();
        return Task.CompletedTask;
    }

    private async Task HandlePreviewFinishMediaAsync(IReadOnlyList<DownloadTask> tasks)
    {
        DownloadTask[] liveTasks = tasks.Where(t => t.CanFinishMedia).ToArray();
        foreach (DownloadTask task in liveTasks)
        {
            task.MediaState = "finalizing";
            task.DownloadSpeed = 0;
        }

        RefreshPreviewUiAfterAction();

        await Task.Delay(1800);
        foreach (DownloadTask task in liveTasks)
        {
            if (Tasks.Contains(task))
            {
                task.MediaState = "completed";
                task.MediaIsLive = false;
                task.TotalLength = task.CompletedLength;
                task.Progress = 100.0;
                task.DownloadSpeed = 0;
                task.Status = "Completed";
            }
        }

        RefreshPreviewUiAfterAction();
    }

    private Task HandlePreviewStopSharingAsync(IReadOnlyList<DownloadTask> tasks)
    {
        foreach (DownloadTask task in tasks)
        {
            if (task.IsSharing)
            {
                task.UploadSpeed = 0;
                task.IsBtSeeder = false;
                task.Status = "Completed";
            }
        }

        RefreshPreviewUiAfterAction();
        return Task.CompletedTask;
    }

    private Task HandlePreviewDeleteAsync(IReadOnlyList<DownloadTask> tasks)
    {
        foreach (DownloadTask task in tasks)
        {
            Tasks.Remove(task);
            _previewSimulationStates.Remove(task.Gid);
        }

        RefreshPreviewUiAfterAction();
        return Task.CompletedTask;
    }

    private int HandlePreviewClearCompleted()
    {
        DownloadTask[] completed = Tasks
            .Where(t => t.Status.Equals("Completed", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        foreach (DownloadTask task in completed)
        {
            Tasks.Remove(task);
            _previewSimulationStates.Remove(task.Gid);
        }

        RefreshPreviewUiAfterAction();
        return completed.Length;
    }

    private void HandlePreviewAddFromDialog(NewDownloadDialog dialog, NewDownloadDialogResult request)
    {
        List<DownloadTask> added = [];

        if (dialog.SubmittedMediaGid is not null && dialog.PreviewSubmittedMedia is not null)
        {
            string source = request.SourceUris.FirstOrDefault() ?? "https://media.omnidown.app/demo/master.m3u8";
            (DownloadTask task, PreviewSimulationState state) = PreviewDataProvider.CreatePreviewTaskFromLink(
                source,
                request.RequestedName,
                request.SaveDirectory,
                request.SplitCount,
                dialog.PreviewSubmittedMedia,
                dialog.PreviewSubmittedMediaFormat);
            Tasks.Insert(0, task);
            _previewSimulationStates[task.Gid] = state;
            added.Add(task);
        }
        else if (request.IsTorrentTask && request.Torrent is not null)
        {
            (DownloadTask task, PreviewSimulationState state) = PreviewDataProvider.CreatePreviewTaskFromTorrent(
                request.Torrent,
                request.SelectedTorrentFileIndexes,
                request.SaveDirectory);
            Tasks.Insert(0, task);
            _previewSimulationStates[task.Gid] = state;
            added.Add(task);
        }
        else
        {
            foreach (string sourceUri in request.SourceUris)
            {
                (DownloadTask task, PreviewSimulationState state) = PreviewDataProvider.CreatePreviewTaskFromLink(
                    sourceUri,
                    request.SourceUris.Count == 1 ? request.RequestedName : string.Empty,
                    request.SaveDirectory,
                    request.SplitCount);
                Tasks.Insert(0, task);
                _previewSimulationStates[task.Gid] = state;
                added.Add(task);
            }
        }

        if (added.Count > 0)
        {
            RefreshPreviewUiAfterAction();
            ShowMessage(
                added.Count == 1
                    ? Strings.Get("TaskAddedMessage")
                    : Strings.Format("TasksAddedMessage", added.Count),
                InfoBarSeverity.Success);
        }
    }

    private void RefreshPreviewUiAfterAction()
    {
        ApplyTaskFilter(_currentTaskFilter);
        UpdateDashboard();
        UpdateGlobalSpeedsFromTasks();
        UpdateTaskbarProgressFromTasks();
        UpdateSelectionCommands();
        UpdateTaskDetailsPane();
    }
}
