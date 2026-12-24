using OmniDown.Models;
using OmniDown.Services.Localization;
using OmniDown.Services.Rpc;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace OmniDown.Services.Downloads;

public sealed partial class DownloadCoordinator
{
    private readonly HashSet<string> _mediaProbeGids = new(StringComparer.OrdinalIgnoreCase);

    internal void SetMediaProbeHidden(string gid, bool hidden)
    {
        if (hidden)
        {
            _mediaProbeGids.Add(gid);
        }
        else
        {
            _mediaProbeGids.Remove(gid);
        }
    }

    internal async Task PublishMediaDownloadAsync(string gid)
    {
        _mediaProbeGids.Remove(gid);
        try
        {
            UpsertTask(await _rpcClient.TellStatusAsync(gid));
        }
        catch (Aria2RpcException)
        {
            // The next task refresh will publish the committed download.
        }
        await SaveAria2SessionAsync(CancellationToken.None);
    }

    internal static string? GetManifestProtocol(string source)
    {
        if (!Uri.TryCreate(source, UriKind.Absolute, out Uri? uri) || !IsHttpSource(source))
        {
            return null;
        }

        return Path.GetExtension(uri.AbsolutePath).ToLowerInvariant() switch
        {
            ".m3u8" => "hls",
            ".mpd" => "dash",
            _ => null
        };
    }

    internal async Task<MediaInspection> InspectMediaAsync(
        string source, string protocol, string directory, int splitCount, CancellationToken cancellationToken)
    {
        Aria2VersionInfo version = await _rpcClient.GetVersionAsync(cancellationToken);
        if (!version.MediaFeatures.Contains("stable-track-ids", StringComparer.Ordinal))
        {
            throw new NotSupportedException(Strings.Get("MediaEngineRequired"));
        }

        cancellationToken.ThrowIfCancellationRequested();
        string gid = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
        SetMediaProbeHidden(gid, true);
        try
        {
            // Await the add response so the temporary task can be removed if the dialog changes.
            await _rpcClient.AddUriAsync(source, null, directory, splitCount, requestOptions: new()
            {
                ["gid"] = gid,
                ["media"] = protocol,
                ["media-pause-after-probe"] = "true"
            });
            Aria2MediaStatus media = await WaitForMediaInspectionAsync(gid, cancellationToken);
            return new MediaInspection(gid, media);
        }
        catch
        {
            await DiscardMediaInspectionAsync(gid);
            throw;
        }
    }

    internal async Task DiscardMediaInspectionAsync(string gid)
    {
        await RemoveReplacementAsync(gid);
        SetMediaProbeHidden(gid, false);
    }

    internal async Task SubmitMediaInspectionAsync(string gid, string name, string directory, int splitCount,
        string video, string audio, string subtitles, string container, int recordTimeSeconds = 0)
    {
        Dictionary<string, string> options = new()
        {
            ["dir"] = directory,
            ["split"] = splitCount.ToString(CultureInfo.InvariantCulture)
        };
        if (!string.IsNullOrWhiteSpace(name))
        {
            options["out"] = name.Trim();
        }
        await _rpcClient.StartProbedMediaAsync(gid, video, audio, subtitles, container, options, recordTimeSeconds);
    }

    internal async Task<Aria2MediaStatus> WaitForMediaInspectionAsync(DownloadTask task)
    {
        try
        {
            return await WaitForMediaInspectionAsync(task.Gid, CancellationToken.None);
        }
        catch (InvalidOperationException)
        {
            task.MediaSelectionPending = false;
            throw;
        }
    }

    private async Task<Aria2MediaStatus> WaitForMediaInspectionAsync(string gid, CancellationToken cancellationToken)
    {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(35));
        try
        {
            while (true)
            {
                Aria2TaskStatus current = await _rpcClient.TellStatusAsync(gid, timeout.Token);
                if (current.Status is "error" or "removed" || current.Media?.State == "error")
                {
                    string? error = current.Media?.Error;
                    throw new InvalidOperationException(
                        string.IsNullOrWhiteSpace(error) ? Strings.Get("MediaProbeFailed") : error);
                }

                if (current.Status == "paused" && current.Media is { State: "awaiting-selection" } media)
                {
                    return media;
                }

                await Task.Delay(250, timeout.Token);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && timeout.IsCancellationRequested)
        {
            throw new TimeoutException(Strings.Get("MediaProbeTimedOut"));
        }
    }

    internal async Task ConfirmMediaDownloadAsync(
        DownloadTask task, string video, string audio, string subtitles, string container, int recordTimeSeconds = 0)
    {
        await _rpcClient.StartProbedMediaAsync(task.Gid, video, audio, subtitles, container, recordTimeSeconds: recordTimeSeconds);
        task.MediaSelectionPending = false;
        task.Status = "Resuming";
        SaveTaskCache();
        await SaveAria2SessionAsync(CancellationToken.None);
    }

    internal async Task FinishMediaAsync(IReadOnlyList<DownloadTask> tasks)
    {
        foreach (DownloadTask task in tasks.Where(task => !string.IsNullOrWhiteSpace(task.Gid) && task.CanFinishMedia))
        {
            await _rpcClient.FinishMediaAsync(task.Gid);
            task.MediaState = "finalizing";
            task.MediaError = string.Empty;
        }

        SaveTaskCache();
        await SaveAria2SessionAsync(CancellationToken.None);
    }

    internal async Task ResumeAllReadyDownloadsAsync()
    {
        IReadOnlyList<Aria2TaskStatus> waiting = await _rpcClient.TellWaitingAsync();
        HashSet<string> pendingMediaGids = _tasks.Where(task => task.MediaSelectionPending)
            .Select(task => task.Gid).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (Aria2TaskStatus remote in waiting.Where(task =>
            task.Status == "paused" && task.Media?.State != "awaiting-selection" &&
            !pendingMediaGids.Contains(task.Gid) && !_mediaProbeGids.Contains(task.Gid)))
        {
            await _rpcClient.UnpauseAsync(remote.Gid);
        }

        await SaveAria2SessionAsync(CancellationToken.None);
    }
}

internal sealed record MediaInspection(string Gid, Aria2MediaStatus Media);
