using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OmniDown.Models;
using OmniDown.Services.Downloads;
using OmniDown.Services.Localization;
using OmniDown.Services.Rpc;
using OmniDown.ViewModels;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace OmniDown.Controls;

public sealed partial class TaskDetailsPaneControl
{
    private readonly ObservableCollection<TaskDetailFileRow> _fileRows = [];
    private readonly ObservableCollection<TaskDetailSourceRow> _sourceRows = [];
    private (DownloadTask Task, string Gid)? _optionTarget;
    private TaskDetailOptions? _loadedOptions;
    private int _optionRequest;
    private bool _savingOptions;

    internal DownloadCoordinator? DetailsCoordinator { get; set; }

    private void InitializeTransferDetails()
    {
        TaskDetailsFilesContent.ItemsSource = _fileRows;
        TaskDetailsSourceContent.ItemsSource = _sourceRows;
        TaskDetailsPeersContent.ItemsSource = _btPeerRows;
        TaskDetailsTrackersContent.ItemsSource = _btTrackerRows;
        TaskDetailsFileListEmpty.Text = Strings.Get("TaskDetailNoFiles");
        TaskDetailsSourceListEmpty.Text = Strings.Get("TaskDetailNoSources");
    }

    internal void RefreshTransferDetails()
    {
        RefreshBtDetails();
        if (Visibility != Visibility.Visible || SelectedTask is null || SelectedSectionTag != "Options")
        {
            if (_optionTarget is not null)
            {
                _optionTarget = null;
                _loadedOptions = null;
                _optionRequest++;
                TaskOptionsEditor.Visibility = Visibility.Collapsed;
                TaskApplyOptionsButton.Visibility = Visibility.Collapsed;
            }
        }

        if (Visibility != Visibility.Visible || SelectedTask is not { } selected)
        {
            return;
        }

        switch (SelectedSectionTag)
        {
            case "Files":
                RefreshFileRows(selected);
                TaskDetailsFileListEmpty.Visibility = _fileRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                break;
            case "Source":
                RefreshUriSources(selected);
                TaskDetailsSourceListEmpty.Visibility = _sourceRows.Count == 0 && !selected.IsEd2kTransfer
                    ? Visibility.Visible : Visibility.Collapsed;
                break;
            case "Options":
                RefreshOptionEditor(selected);
                break;
            case "Activity":
                TaskDetailsActiveConnectionsText.Text = string.IsNullOrWhiteSpace(selected.DetailConnections)
                    ? "—" : selected.DetailConnections;
                break;
            case "Summary":
                RefreshMediaSummary(selected);
                break;
        }
    }

    private void RefreshFileRows(DownloadTask task) =>
        UpdateRows(_fileRows, GetFileRows(task), static (row, updated) => row.TryUpdate(updated));

    private IEnumerable<TaskDetailFileRow> GetFileRows(DownloadTask task)
    {
        bool any = false;
        foreach (Aria2FileStatus file in task.DetailFiles)
        {
            if (string.IsNullOrWhiteSpace(file.Path))
            {
                continue;
            }
            any = true;
            string name = task.IsPeerTransfer && Path.IsPathFullyQualified(task.SaveDirectory)
                ? Path.GetRelativePath(task.SaveDirectory, file.Path) : Path.GetFileName(file.Path);
            long length = ParseLength(file.Length);
            long completed = ParseLength(file.CompletedLength);
            double progress = length > 0 ? Math.Clamp(completed * 100d / length, 0, 100) : 0;
            string selection = file.Selected switch
            {
                "true" => Strings.Get("TaskDetailFileSelected"),
                "false" => Strings.Get("TaskDetailFileSkipped"),
                _ => Strings.Get("TaskDetailUnknown")
            };
            int.TryParse(file.Index, NumberStyles.None, CultureInfo.InvariantCulture, out int index);
            string priority = _btPriorities.GetValueOrDefault(index) ??
                (string.IsNullOrWhiteSpace(file.Priority) ? file.Selected == "false" ? "off" : "normal" : file.Priority);
            bool editable = index > 0 && _btPriorityAvailable && CanEditBtTask(task);
            yield return new TaskDetailFileRow(name, FileMetrics(length, completed, progress, selection),
                progress, length > 0 ? Visibility.Visible : Visibility.Collapsed, index,
                priority is "off" or "high" or "top" ? priority : "normal",
                editable ? Visibility.Visible : Visibility.Collapsed);
        }

        if (!any && !task.IsPeerTransfer && !string.IsNullOrWhiteSpace(task.LocalFilePath))
        {
            yield return new TaskDetailFileRow(Path.GetFileName(task.LocalFilePath),
                FileMetrics(task.TotalLength, task.CompletedLength, task.Progress, Strings.Get("TaskDetailArchivedFile")),
                Math.Clamp(task.Progress, 0, 100), task.TotalLength > 0 ? Visibility.Visible : Visibility.Collapsed);
        }
    }

    private static string FileMetrics(long length, long completed, double progress, string selection) => length > 0
        ? Strings.Format("TaskDetailFileMetrics", FormatBytesForDetails(completed),
            FormatBytesForDetails(length), Math.Clamp(progress, 0, 100), selection)
        : Strings.Format("TaskDetailFileMetricsUnknown", FormatBytesForDetails(completed), selection);

    private static long ParseLength(string value) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long number) ? number : 0;

    private void RefreshUriSources(DownloadTask task)
    {
        if (task.IsEd2kTransfer)
        {
            _sourceRows.Clear();
            return;
        }
        var uris = task.DetailFiles.SelectMany((file, index) => file.Uris
                .Select(uri => (FileIndex: string.IsNullOrEmpty(file.Index) ? (index + 1).ToString(CultureInfo.CurrentCulture) : file.Index, Uri: uri)))
            .Where(row => !string.IsNullOrWhiteSpace(row.Uri.Uri))
            .ToArray();
        bool live = task.IsAria2SessionAttached &&
            !task.Status.Equals("completed", StringComparison.OrdinalIgnoreCase) && !task.IsError;
        Visibility statusVisibility = live ? Visibility.Visible : Visibility.Collapsed;
        string primary = string.IsNullOrWhiteSpace(task.SourceUri) ? uris.FirstOrDefault().Uri?.Uri ?? string.Empty : task.SourceUri;
        TaskDetailsPrimaryUrlText.Text = string.IsNullOrWhiteSpace(primary) ? "—" : MaskSourceUrl(primary);
        TaskDetailsSourceFilesText.Text = task.DetailFiles.Count == 0 ? "—" :
            Strings.Format("TaskDetailsSourceFilesCount", task.DetailFiles.Count(file => file.Selected == "true"), task.DetailFiles.Count);
        TaskDetailsMirrorCountText.Text = task.DetailFiles.Count == 0 ? "—" : uris.Length.ToString(CultureInfo.CurrentCulture);
        TaskDetailsSourceCountsText.Text = Strings.Format("TaskDetailsSourceFilesCount",
            uris.Count(row => row.Uri.Status == "used"), uris.Count(row => row.Uri.Status == "waiting"));
        TaskDetailsSourceCountsRow.Visibility = statusVisibility;
        TaskDetailsSourceStateHeader.Visibility = statusVisibility;
        TaskDetailsSourceTableHeader.Visibility = uris.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        UpdateRows(_sourceRows, uris.Select(row => new TaskDetailSourceRow(row.FileIndex, MaskSourceUrl(row.Uri.Uri), Strings.Get(row.Uri.Status switch
            {
                "used" => "TaskDetailSourceUsed",
                "waiting" => "TaskDetailSourceWaiting",
                _ => "TaskDetailUnknown"
            }), statusVisibility)));
    }

    private static string MaskSourceUrl(string source)
    {
        if (!Uri.TryCreate(source, UriKind.Absolute, out Uri? uri) || uri.Scheme is not ("http" or "https" or "ftp" or "sftp" or "udp"))
        {
            return source;
        }
        if (string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment))
        {
            return source;
        }
        string url = uri.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.UriEscaped);
        return string.IsNullOrEmpty(uri.Query) ? url : url + "?…";
    }

    private static void UpdateRows<T>(ObservableCollection<T> rows, IEnumerable<T> values, Func<T, T, bool>? tryUpdate = null)
    {
        int index = 0;
        foreach (T value in values)
        {
            if (index >= rows.Count)
            {
                rows.Add(value);
            }
            else if (!EqualityComparer<T>.Default.Equals(rows[index], value) && tryUpdate?.Invoke(rows[index], value) != true)
            {
                rows[index] = value;
            }
            index++;
        }
        while (rows.Count > index)
        {
            rows.RemoveAt(rows.Count - 1);
        }
    }

    private void RefreshMediaSummary(DownloadTask task)
    {
        TaskDetailsMediaCard.Visibility = string.IsNullOrEmpty(task.MediaState) ? Visibility.Collapsed : Visibility.Visible;
        if (TaskDetailsMediaCard.Visibility == Visibility.Collapsed)
        {
            return;
        }
        DownloadMediaDetails? media = task.MediaDetails;
        string stage = Strings.Get(task.MediaState switch
        {
            "waiting" => "TaskDetailMediaWaiting",
            "probing" => "MediaInspecting",
            "awaiting-selection" => "MediaChooseTracks",
            "downloading" => "TaskDetailMediaDownloading",
            "recording" => "TaskDetailMediaRecording",
            "finalizing" => "MediaFinalizing",
            "paused" => "TaskDetailMediaPaused",
            "complete" => "TaskDetailMediaComplete",
            "error" => "TaskDetailMediaFailed",
            "removed" => "TaskDetailMediaRemoved",
            _ => "TaskDetailUnknown"
        });
        string protocol = media?.Protocol.ToUpperInvariant() ?? string.Empty;
        string format = media?.Format ?? DownloadMediaDetails.GetOutputFormat(task.LocalFilePath);
        TaskDetailsMediaDescription.Text = string.Join(" · ", new[] { protocol, format, stage }
            .Where(value => !string.IsNullOrWhiteSpace(value)));
        string[] tracks = media?.Tracks.Select(track =>
        {
            string type = Strings.Get(track.Type switch
            {
                "video" => "MediaVideoTrack",
                "audio" => "MediaAudioTrack",
                "subtitle" => "MediaSubtitleTrack",
                "muxed" => "TaskDetailMediaMuxed",
                _ => "TaskDetailUnknown"
            });
            string description = MediaTrackPicker.DescribeTrack(track);
            return string.IsNullOrEmpty(description) ? type : $"{type} · {description}";
        }).ToArray() ?? [];
        TaskDetailsMediaText.Text = string.Join(Environment.NewLine, tracks);
        TaskDetailsMediaText.Visibility = tracks.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RefreshOptionEditor(DownloadTask task)
    {
        if (DetailsCoordinator is not { } coordinator)
        {
            return;
        }
        if (!task.IsAria2SessionAttached || string.IsNullOrEmpty(task.Gid) ||
            task.Status.Equals("completed", StringComparison.OrdinalIgnoreCase) || task.IsError)
        {
            _optionTarget = null;
            _loadedOptions = null;
            TaskOptionsEditor.Visibility = Visibility.Collapsed;
            TaskApplyOptionsButton.Visibility = Visibility.Collapsed;
            ShowOptionsNotice("TaskDetailOptionsUnavailable", InfoBarSeverity.Informational);
            return;
        }
        if (_optionTarget == (task, task.Gid))
        {
            UpdateOptionEditorAvailability(task);
            return;
        }

        _optionTarget = (task, task.Gid);
        _loadedOptions = null;
        TaskOptionsEditor.Visibility = Visibility.Collapsed;
        TaskApplyOptionsButton.Visibility = Visibility.Collapsed;
        ShowOptionsNotice("TaskDetailOptionsLoading", InfoBarSeverity.Informational);
        _ = LoadOptionsAsync(coordinator, task, ++_optionRequest);
    }

    private async Task LoadOptionsAsync(DownloadCoordinator coordinator, DownloadTask task, int request)
    {
        try
        {
            TaskDetailOptions options = await coordinator.ReadTaskDetailOptionsAsync(task);
            if (IsCurrentOptionsRequest(task, request))
            {
                ShowOptionValues(task, options);
                TaskOptionsNotice.IsOpen = false;
            }
        }
        catch (Exception)
        {
            if (IsCurrentOptionsRequest(task, request))
            {
                ShowOptionsNotice("TaskDetailOptionsReadFailed", InfoBarSeverity.Warning);
            }
        }
    }

    private bool IsCurrentOptionsRequest(DownloadTask task, int request) =>
        request == _optionRequest && _optionTarget == (task, task.Gid) && SelectedTask == task &&
        SelectedSectionTag == "Options" && Visibility == Visibility.Visible;

    private void ShowOptionValues(DownloadTask task, TaskDetailOptions options)
    {
        _loadedOptions = options;
        TaskSplitInput.Value = options.Split ?? double.NaN;
        TaskConnectionsInput.Value = options.Connections ?? double.NaN;
        TaskProxyInput.Text = options.Proxy;
        TaskUserAgentText.Text = string.IsNullOrWhiteSpace(options.UserAgent) ? "—" : options.UserAgent;
        TaskRefererText.Text = string.IsNullOrWhiteSpace(options.Referer) ? "—" : MaskSourceUrl(options.Referer);
        TaskCredentialsText.Text = options.RequestCredentials ? Strings.Get("TaskDetailRequestCredentials") : string.Empty;
        TaskCredentialsText.Visibility = options.RequestCredentials ? Visibility.Visible : Visibility.Collapsed;
        TaskOptionsEditor.Visibility = Visibility.Visible;
        TaskApplyOptionsButton.Visibility = Visibility.Visible;
        UpdateOptionEditorAvailability(task);
    }

    private void UpdateOptionEditorAvailability(DownloadTask task)
    {
        if (_loadedOptions is not { } options)
        {
            return;
        }
        bool canEditConnection = !_savingOptions && CanEditTaskConnection(task);
        TaskSplitInput.IsEnabled = canEditConnection && options.Split.HasValue;
        TaskConnectionsInput.IsEnabled = canEditConnection && options.Connections.HasValue;
        TaskProxyInput.IsEnabled = canEditConnection && !options.ProxyCredentials;
        TaskProxyDescription.Text = Strings.Get(options.ProxyCredentials ? "TaskDetailProxyCredentials" :
            CanEditTaskConnection(task) ? "TaskDetailProxyAddressHelp" : "TaskDetailProxyPauseHelp");
        TaskApplyOptionsButton.IsEnabled = !_savingOptions &&
            (TaskSplitInput.IsEnabled || TaskConnectionsInput.IsEnabled || TaskProxyInput.IsEnabled);
    }

    private static bool CanEditTaskConnection(DownloadTask task) =>
        !task.IsPeerTransfer && !task.IsEd2kTransfer && !task.MediaSelectionPending &&
        (task.IsPaused || task.Status.Equals("Waiting", StringComparison.OrdinalIgnoreCase));

    private async void TaskApplyOptionsButton_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedTask is not { } task || DetailsCoordinator is not { } coordinator ||
            _loadedOptions is not { } previous || _savingOptions || _optionTarget != (task, task.Gid))
        {
            return;
        }

        int request = _optionRequest;
        string gid = task.Gid;
        Dictionary<string, string> changes = new();
        if (!TryAddNumber(TaskSplitInput, previous.Split, "split") ||
            !TryAddNumber(TaskConnectionsInput, previous.Connections, "max-connection-per-server"))
        {
            ShowOptionsNotice("TaskDetailInvalidNumber", InfoBarSeverity.Warning);
            return;
        }
        if (TaskProxyInput.IsEnabled)
        {
            string proxy = TaskProxyInput.Text.Trim();
            if (proxy.Length != 0)
            {
                if (!Uri.TryCreate(proxy, UriKind.Absolute, out Uri? url) || url.Scheme is not ("http" or "https") ||
                    string.IsNullOrEmpty(url.Host) || !string.IsNullOrEmpty(url.UserInfo) ||
                    url.AbsolutePath != "/" || !string.IsNullOrEmpty(url.Query) || !string.IsNullOrEmpty(url.Fragment))
                {
                    ShowOptionsNotice("TaskDetailInvalidProxy", InfoBarSeverity.Warning);
                    return;
                }
                proxy = url.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped);
            }
            if (!string.Equals(proxy, previous.Proxy, StringComparison.OrdinalIgnoreCase))
            {
                changes[previous.ProxyKey] = proxy;
                if (proxy.Length == 0)
                {
                    changes["all-proxy"] = string.Empty;
                }
            }
        }
        if (changes.Count == 0)
        {
            return;
        }

        _savingOptions = true;
        UpdateOptionEditorAvailability(task);
        try
        {
            await coordinator.ApplyTaskDetailOptionsAsync(gid, changes);
            TaskDetailOptions actual = await coordinator.ReadTaskDetailOptionsAsync(task);
            if (IsCurrentOptionsRequest(task, request))
            {
                ShowOptionValues(task, actual);
                bool confirmed = changes.All(change => change.Key switch
                {
                    "split" => Matches(actual.Split, change.Value),
                    "max-connection-per-server" => Matches(actual.Connections, change.Value),
                    _ => string.Equals(actual.Proxy, change.Value, StringComparison.OrdinalIgnoreCase)
                });
                ShowOptionsNotice(confirmed ? "TaskDetailOptionsSaved" : "TaskDetailOptionsNotConfirmed",
                    confirmed ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
            }
        }
        catch (Exception)
        {
            if (IsCurrentOptionsRequest(task, request))
            {
                ShowOptionsNotice("TaskDetailOptionsWriteFailed", InfoBarSeverity.Warning);
            }
        }
        finally
        {
            _savingOptions = false;
            if (SelectedTask is { } current && SelectedSectionTag == "Options")
            {
                UpdateOptionEditorAvailability(current);
            }
        }

        bool TryAddNumber(NumberBox input, int? original, string key)
        {
            if (!input.IsEnabled)
            {
                return true;
            }
            double value = input.Value;
            if (!double.IsFinite(value) || value < input.Minimum || value > input.Maximum || Math.Truncate(value) != value)
            {
                return false;
            }
            int rounded = (int)value;
            if (rounded != original)
            {
                changes[key] = rounded.ToString(CultureInfo.InvariantCulture);
            }
            return true;
        }

        static bool Matches(int? actual, string expected) =>
            actual?.ToString(CultureInfo.InvariantCulture) == expected;
    }

    private void ShowOptionsNotice(string resource, InfoBarSeverity severity)
    {
        TaskOptionsNotice.Message = Strings.Get(resource);
        TaskOptionsNotice.Severity = severity;
        TaskOptionsNotice.IsOpen = true;
    }
}
