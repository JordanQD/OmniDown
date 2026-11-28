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
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;

namespace OmniDown.Controls;

public sealed partial class TaskDetailsPaneControl
{
    private readonly ObservableCollection<TaskDetailBtRow> _btPeerRows = [];
    private readonly ObservableCollection<TaskDetailBtRow> _btTrackerRows = [];
    private IReadOnlyDictionary<int, string> _btPriorities = new Dictionary<int, string>();
    private Aria2BtTracker[] _btRuntimeTrackers = [];
    private (string Gid, string Section, bool Active)? _btScope;
    private long _btRevision;
    private long _nextBtRead;
    private bool _btReading;
    private bool _btEditing;
    private bool _btTrackerAvailable;
    private bool _btPriorityAvailable;

    private static bool IsBtTask(DownloadTask task) => task.IsPeerTransfer && !task.IsEd2kTransfer;

    private static bool HasBtSession(DownloadTask task) => IsBtTask(task) && task.IsAria2SessionAttached &&
        !string.IsNullOrEmpty(task.Gid) && !task.IsError &&
        !task.Status.Equals("completed", StringComparison.OrdinalIgnoreCase);

    private static bool CanEditBtTask(DownloadTask task) => HasBtSession(task) && !task.IsMetadataTransfer &&
        task.BitTorrentDetails is { FileSelectionState: not "awaiting" };

    private void RefreshBtDetails()
    {
        string section = SelectedSectionTag;
        if (Visibility != Visibility.Visible || SelectedTask is not { } task || !IsBtTask(task) ||
            section is not ("Status" or "Files" or "Peers" or "Trackers"))
        {
            if (_btScope is not null)
            {
                ChangeBtScope(null);
            }
            return;
        }

        var scope = (task.Gid, section, section != "Files" && task.IsBtRuntimeActive);
        if (_btScope != scope)
        {
            ChangeBtScope(scope);
        }

        if (section == "Status")
        {
            RenderBtStatus(task);
            return;
        }
        if (section == "Trackers")
        {
            RenderBtTrackers(task);
        }
        else if (section == "Peers" && !task.IsBtRuntimeActive)
        {
            SetBtNotice(BtPeersNotice, "BtPeersInactive");
        }

        if (!HasBtSession(task) || _btReading || _btEditing || Environment.TickCount64 < _nextBtRead ||
            DetailsCoordinator is not { } coordinator)
        {
            return;
        }
        if ((section is "Peers" or "Trackers") && !task.IsBtRuntimeActive ||
            section == "Files" && !CanEditBtTask(task))
        {
            return;
        }

        _btReading = true;
        _ = ReadBtSectionAsync(coordinator, task, section, _btRevision);
    }

    private void ChangeBtScope((string Gid, string Section, bool Active)? scope)
    {
        _btScope = scope;
        _btRevision++;
        _nextBtRead = 0;
        _btReading = false;
        _btPriorityAvailable = false;
        _btTrackerAvailable = false;
        _btPriorities = new Dictionary<int, string>();
        _btRuntimeTrackers = [];
        _btPeerRows.Clear();
        _btTrackerRows.Clear();
        SetBtNotice(BtPeersNotice, "BtDetailsLoading");
        SetBtNotice(BtTrackersNotice, "BtDetailsLoading");
    }

    private static void SetBtNotice(TextBlock notice, string? resource)
    {
        notice.Text = resource is null ? string.Empty : Strings.Get(resource);
        notice.Visibility = resource is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private async Task ReadBtSectionAsync(DownloadCoordinator coordinator, DownloadTask task, string section, long revision)
    {
        string gid = task.Gid;
        try
        {
            switch (section)
            {
                case "Peers":
                    Aria2BtPeer[] peers = await coordinator.ReadBtPeersAsync(gid);
                    if (revision == _btRevision)
                    {
                        UpdateRows(_btPeerRows, peers.Select(peer => FormatBtPeer(peer, task.BtPieceCount)));
                        SetBtNotice(BtPeersNotice, _btPeerRows.Count == 0 ? "BtNoPeers" : null);
                    }
                    break;
                case "Trackers":
                    if (!_btTrackerAvailable && !await coordinator.SupportsBtDetailsEditingAsync())
                    {
                        if (revision == _btRevision)
                        {
                            SetBtNotice(BtTrackersNotice, "BtTrackerUnsupported");
                            _nextBtRead = long.MaxValue;
                        }
                        return;
                    }
                    Aria2BtTracker[] trackers = await coordinator.ReadBtTrackersAsync(gid);
                    if (revision == _btRevision)
                    {
                        _btRuntimeTrackers = trackers;
                        _btTrackerAvailable = true;
                        SetBtNotice(BtTrackersNotice, trackers.Length == 0 ? "BtNoTrackers" : null);
                        RenderBtTrackers(task);
                    }
                    break;
                case "Files":
                    bool supported = await coordinator.SupportsBtDetailsEditingAsync();
                    IReadOnlyDictionary<int, string>? priorities = supported
                        ? await coordinator.ReadBtFilePrioritiesAsync(gid) : null;
                    if (revision == _btRevision)
                    {
                        _btPriorityAvailable = priorities is not null;
                        if (priorities is not null)
                        {
                            _btPriorities = priorities;
                            RefreshFileRows(task);
                        }
                    }
                    break;
            }
        }
        catch (Exception)
        {
            if (revision == _btRevision)
            {
                if (section == "Peers")
                {
                    _btPeerRows.Clear();
                    SetBtNotice(BtPeersNotice, "BtReadFailed");
                }
                else if (section == "Trackers")
                {
                    _btTrackerAvailable = false;
                    SetBtNotice(BtTrackersNotice, "BtReadFailed");
                    RenderBtTrackers(task);
                }
            }
        }
        finally
        {
            if (revision == _btRevision)
            {
                _btReading = false;
                if (_nextBtRead != long.MaxValue)
                {
                    _nextBtRead = section == "Files" ? long.MaxValue : Environment.TickCount64 + 2000;
                }
            }
        }
    }

    private void RenderBtStatus(DownloadTask task)
    {
        Aria2BtDetails? bt = task.BitTorrentDetails;
        BtStateText.Text = Strings.Get((bt?.FileSelectionState, task.IsMetadataTransfer, task.IsBtSeeder,
            task.IsPaused ? "paused" : bt?.State) switch
        {
            ("awaiting", _, _, _) => "BtWaitingForFiles",
            (_, true, _, _) => "BtReadingMetadata",
            (_, _, _, "paused") => "BtPaused",
            (_, _, true, _) or (_, _, _, "seeding") => "BtSeeding",
            (_, _, _, "downloading") => "BtDownloading",
            (_, _, _, "checking" or "checking_files" or "checking_resume_data") => "BtChecking",
            (_, _, _, "finished" or "complete") => "TaskDetailMediaComplete",
            _ => "TaskDetailUnknown"
        });
        Aria2FileStatus[] selected = task.DetailFiles.Where(file => file.Selected == "true").ToArray();
        BtFilesText.Text = task.DetailFiles.Count == 0 ? "—" : Strings.Format("BtSelectedFileSummary",
            selected.Length, task.DetailFiles.Count, FormatBytesForDetails(selected.Sum(file => ParseLength(file.Length))));
        BtPeersText.Text = bt?.Peers is not { Length: > 0 } peers ? "—" :
            Strings.Format("BtPeerSummary", peers, bt.Seeds ?? "—");
        BtUploadedText.Text = FormatBytesForDetails(task.BtUploadedBytes);
        long payload = task.CompletedLength > 0 ? task.CompletedLength : task.IsBtSeeder ? task.TotalLength : 0;
        BtRatioText.Text = payload > 0 ? (task.BtUploadedBytes / (double)payload).ToString("0.00", CultureInfo.CurrentCulture) : "—";
        BtSeedingTimeText.Text = long.TryParse(bt?.SeedingTime, out long seconds) && seconds >= 0 &&
            seconds < TimeSpan.MaxValue.TotalSeconds ? TimeSpan.FromSeconds(seconds).ToString("g", CultureInfo.CurrentCulture) : "—";
        BtAvailabilityText.Text = bt?.Availability is { Length: > 0 } availability ? availability : "—";
        BtCurrentTrackerText.Text = bt?.CurrentTracker is { Length: > 0 } tracker ? MaskSourceUrl(tracker) : "—";
    }

    private void RenderBtTrackers(DownloadTask task)
    {
        bool live = HasBtSession(task) && task.IsBtRuntimeActive;
        bool editable = live && _btTrackerAvailable && CanEditBtTask(task) && !_btEditing;
        BtEditTrackersButton.IsEnabled = editable;
        BtEditWebSeedsButton.IsEnabled = editable;
        BtWebSeedsText.Text = task.BitTorrentDetails?.WebSeeds is { Length: > 0 } urls
            ? string.Join(Environment.NewLine, urls.Select(MaskSourceUrl))
            : Strings.Get("BtNoWebSeeds");
        if (!live)
        {
            SetBtNotice(BtTrackersNotice, "BtTrackersInactive");
        }
        UpdateRows(_btTrackerRows, (live && _btTrackerAvailable ? _btRuntimeTrackers : ReadConfiguredTrackers(task))
            .Select(FormatBtTracker));
    }

    private static IEnumerable<Aria2BtTracker> ReadConfiguredTrackers(DownloadTask task) =>
        (task.BitTorrentDetails?.AnnounceList ?? [])
            .SelectMany((tier, index) => tier.Select(url =>
                new Aria2BtTracker(url, index.ToString(CultureInfo.InvariantCulture), null)));

    private static TaskDetailBtRow FormatBtTracker(Aria2BtTracker tracker)
    {
        int tier = int.TryParse(tracker.Tier, out int tierIndex) && tierIndex >= 0 && tierIndex < int.MaxValue ? tierIndex + 1 : 1;
        string protocol = Uri.TryCreate(tracker.Url, UriKind.Absolute, out Uri? uri) ? uri.Scheme.ToUpperInvariant() : "—";
        string status = Strings.Get(tracker.Status switch
        {
            "working" => "BtTrackerWorking",
            "updating" => "BtTrackerUpdating",
            "error" => "BtTrackerError",
            "not_contacted" or "not-contacted" => "BtTrackerIdle",
            null or "" => "BtTrackerConfigured",
            _ => "TaskDetailUnknown"
        });
        string counts = int.TryParse(tracker.Seeders, out int seeds) && seeds >= 0 &&
            int.TryParse(tracker.Leechers, out int leeches) && leeches >= 0
            ? $" · {Strings.Format("BtTrackerCounts", seeds, leeches)}" : string.Empty;
        return new TaskDetailBtRow(MaskSourceUrl(tracker.Url),
            $"{Strings.Format("BtTrackerTier", tier)} · {protocol} · {status}{counts}");
    }

    private static TaskDetailBtRow FormatBtPeer(Aria2BtPeer peer, int pieces)
    {
        string host = string.IsNullOrWhiteSpace(peer.Ip) ? "—" : peer.Ip;
        if (!string.IsNullOrWhiteSpace(peer.Port))
        {
            host = host.Contains(':') ? $"[{host}]:{peer.Port}" : $"{host}:{peer.Port}";
        }
        string progress = "—";
        if (peer.Seeder == "true")
        {
            progress = 1d.ToString("P0", CultureInfo.CurrentCulture);
        }
        else if (pieces > 0 && peer.Bitfield is { Length: > 0 } bitfield)
        {
            try
            {
                byte[] bytes = Convert.FromHexString(bitfield);
                int complete = 0;
                for (int i = 0; i < bytes.Length && i * 8 < pieces; i++)
                {
                    int bits = Math.Min(8, pieces - i * 8);
                    complete += BitOperations.PopCount((uint)(bytes[i] & (0xff << (8 - bits))));
                }
                progress = (complete / (double)pieces).ToString("P0", CultureInfo.CurrentCulture);
            }
            catch (FormatException)
            {
                // Engines may omit the bitfield for a peer still connecting.
            }
        }
        if (progress == "—" && double.TryParse(peer.Progress, NumberStyles.Float, CultureInfo.InvariantCulture, out double fraction) &&
            double.IsFinite(fraction) && fraction is >= 0 and <= 1)
        {
            progress = fraction.ToString("P0", CultureInfo.CurrentCulture);
        }
        string status = peer.Seeder == "true" ? Strings.Get("BtSeeder") : Strings.Get(peer.State switch
        {
            "connecting" or "handshaking" => "BtPeerConnecting",
            "queued" => "TaskDetailSourceWaiting",
            "failed" => "BtTrackerError",
            _ => "BtPeerConnected"
        });
        if (peer.Transport is "tcp" or "utp")
        {
            status += $" · {peer.Transport.ToUpperInvariant()}";
        }
        if (peer.PeerChoking == "true")
        {
            status += $" · {Strings.Get("BtPeerChokesDownload")}";
        }
        if (peer.AmChoking == "true")
        {
            status += $" · {Strings.Get("BtPeerChokesUpload")}";
        }
        string title = string.IsNullOrWhiteSpace(peer.Client) ? host : $"{host} · {peer.Client}";
        string down = FormatBytesForDetails(ParseLength(peer.DownloadSpeed ?? string.Empty));
        string up = FormatBytesForDetails(ParseLength(peer.UploadSpeed ?? string.Empty));
        return new TaskDetailBtRow(title, Strings.Format("BtPeerRow", progress, status, down, up));
    }

    private async void BtFilePriority_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not ComboBox { DataContext: TaskDetailFileRow row, SelectedItem: ComboBoxItem { Tag: string value } } input ||
            value == row.Priority || row.PriorityVisibility != Visibility.Visible || SelectedSectionTag != "Files")
        {
            return;
        }

        if (!_btPriorityAvailable || _btEditing || SelectedTask is not { } task || !CanEditBtTask(task) ||
            DetailsCoordinator is not { } coordinator)
        {
            input.SelectedValue = row.Priority;
            return;
        }

        string gid = task.Gid;
        _btEditing = true;
        try
        {
            IReadOnlyDictionary<int, string> priorities = await coordinator.SetBtFilePriorityAsync(gid, row.Index, value);
            if (SelectedTask == task && task.Gid == gid && SelectedSectionTag == "Files")
            {
                _btPriorities = priorities;
                RefreshFileRows(task);
            }
        }
        catch (Exception)
        {
            if (SelectedTask == task && task.Gid == gid && ReferenceEquals(input.DataContext, row))
            {
                input.SelectedValue = row.Priority;
            }
            await ShowBtEditErrorAsync();
        }
        finally
        {
            _btEditing = false;
        }
    }

    private async void BtEditTrackersButton_Click(object sender, RoutedEventArgs e) => await EditBtSourcesAsync(true);
    private async void BtEditWebSeedsButton_Click(object sender, RoutedEventArgs e) => await EditBtSourcesAsync(false);

    private async Task EditBtSourcesAsync(bool trackers)
    {
        if (_btEditing || !_btTrackerAvailable || SelectedTask is not { } task || !CanEditBtTask(task) ||
            !task.IsBtRuntimeActive || DetailsCoordinator is not { } coordinator)
        {
            return;
        }
        string gid = task.Gid;
        Aria2BtTracker[] originalTrackers = _btRuntimeTrackers;
        string[] originalUrls = trackers ? originalTrackers.Select(row => row.Url).ToArray() :
            task.BitTorrentDetails?.WebSeeds ?? [];
        TextBox input = new()
        {
            Text = string.Join(Environment.NewLine, originalUrls),
            Header = Strings.Get("BtOneUrlPerLine"),
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 180
        };
        InfoBar invalid = new() { Severity = InfoBarSeverity.Error, IsClosable = false, Message = Strings.Get("BtInvalidUrl") };
        StackPanel content = new() { Spacing = 8 };
        content.Children.Add(input);
        content.Children.Add(invalid);
        ContentDialog dialog = CreateBtDialog(trackers ? "BtEditTrackerTitle" : "BtEditWebSeedTitle", content);
        string[] urls = [];
        dialog.PrimaryButtonClick += (_, args) =>
        {
            urls = input.Text.Split(['\n', '\r'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Distinct(StringComparer.Ordinal).ToArray();
            invalid.IsOpen = args.Cancel = urls.Any(url => !Uri.TryCreate(url, UriKind.Absolute, out Uri? parsed) ||
                string.IsNullOrEmpty(parsed.Host) || (parsed.Scheme is not ("http" or "https") && !(trackers && parsed.Scheme == "udp")));
        };

        _btEditing = true;
        RenderBtTrackers(task);
        try
        {
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || urls.SequenceEqual(originalUrls) ||
                task.Gid != gid || !CanEditBtTask(task) || !task.IsBtRuntimeActive)
            {
                return;
            }
            if (trackers)
            {
                var oldTiers = originalTrackers.GroupBy(row => row.Url, StringComparer.Ordinal)
                    .ToDictionary(group => group.Key, group => group.First().Tier, StringComparer.Ordinal);
                await coordinator.UpdateBtTrackersAsync(gid, urls.Select(url => new Aria2BtTrackerConfig(url,
                    int.TryParse(oldTiers.GetValueOrDefault(url), out int tier) ? tier : 0)).ToArray());
            }
            else
            {
                await coordinator.UpdateBtWebSeedsAsync(gid, urls);
            }
            _nextBtRead = 0;
        }
        catch (Exception)
        {
            await ShowBtEditErrorAsync();
        }
        finally
        {
            _btEditing = false;
            RefreshTransferDetails();
        }
    }

    private ContentDialog CreateBtDialog(string title, FrameworkElement content) => new()
    {
        XamlRoot = XamlRoot,
        Title = Strings.Get(title),
        Content = content,
        CloseButtonText = Strings.Get("CancelButtonText"),
        PrimaryButtonText = Strings.Get("TaskDetailApplyBt"),
        DefaultButton = ContentDialogButton.Primary
    };

    private async Task ShowBtEditErrorAsync()
    {
        if (XamlRoot is not null)
        {
            ContentDialog error = new()
            {
                XamlRoot = XamlRoot,
                Content = Strings.Get("BtEditFailed"),
                CloseButtonText = Strings.Get("CancelButtonText")
            };
            await error.ShowAsync();
        }
    }
}
