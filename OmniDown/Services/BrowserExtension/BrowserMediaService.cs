using OmniDown.Services.Rpc;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace OmniDown.Services.BrowserExtension;

// Called on the window dispatcher, like the other extension download handlers.
internal sealed class BrowserMediaService(
    Aria2RpcClient rpc,
    Func<(string Directory, int SplitCount)> getDestination,
    Action<string, bool> setProbeHidden,
    Func<string, Task> publishDownload)
{
    private static readonly TimeSpan ProbeLease = TimeSpan.FromMinutes(5);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly Dictionary<Guid, Probe> _probes = [];

    internal async Task<BrowserMediaResponse> HandleAsync(string method, string path, string body)
    {
        try
        {
            if (method == "GET" && path == "/media/v2/capabilities")
            {
                Aria2VersionInfo version = await rpc.GetVersionAsync();
                return version.MediaFeatures.Contains("stable-track-ids") && version.MediaFeatures.Contains("request-contexts")
                    ? BrowserMediaResponse.Ok(new { product = BrowserExtensionApiServer.Product, protocolVersion = 2,
                        sourceKinds = new[] { "hls", "dash" }, requestContexts = true })
                    : BrowserMediaResponse.Error(503, "integration_unavailable");
            }

            string[] parts = path.Split('/');
            if (method == "POST" && path == "/media/v2/probes")
            {
                return CreateProbe(body);
            }
            if (parts is not ["", "media", "v2", "probes", _, ..] || !Guid.TryParse(parts[4], out Guid id) ||
                !_probes.TryGetValue(id, out Probe? probe))
            {
                return BrowserMediaResponse.Error(404, "not_found");
            }
            if (DateTimeOffset.UtcNow >= probe.ExpiresAt && probe.State is not ("submitted" or "submitting"))
            {
                return BrowserMediaResponse.Error(410, "expired");
            }

            return (method, parts.Length) switch
            {
                ("GET", 5) => await ReadProbeAsync(probe),
                ("POST", 6) when parts[5] == "submit" => await SubmitAsync(probe, JsonSerializer.Deserialize<Submission>(body, Json)),
                ("POST", 6) when parts[5] == "cancel" => await CancelAsync(probe),
                _ => BrowserMediaResponse.Error(404, "not_found")
            };
        }
        catch (JsonException)
        {
            return BrowserMediaResponse.Error(400, "unsupported_source");
        }
        catch (Exception ex) when (ex is Aria2RpcException or System.Net.Http.HttpRequestException or OperationCanceledException)
        {
            return BrowserMediaResponse.Error(503, "unavailable");
        }
    }

    private BrowserMediaResponse CreateProbe(string body)
    {
        ProbeRequest? request = JsonSerializer.Deserialize<ProbeRequest>(body, Json);
        if (request?.Source is not { } source || request.Id == Guid.Empty ||
            source.Kind is not ("hls" or "dash") || source.Input is not null || !IsHttpUrl(source.Url) ||
            source.Title is null or { Length: > 512 } || source.RequestContexts is null or { Length: > 8 } ||
            !source.RequestContexts.All(IsValidContext))
        {
            return BrowserMediaResponse.Error(400, "unsupported_source");
        }

        string fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body)));
        if (_probes.TryGetValue(request.Id, out Probe? previous))
        {
            return previous.Fingerprint != fingerprint ? BrowserMediaResponse.Error(409, "conflict") :
                DateTimeOffset.UtcNow >= previous.ExpiresAt ? BrowserMediaResponse.Error(410, "expired") : Snapshot(previous);
        }
        if (_probes.Values.Count(item => item.State is "probing" or "ready" or "submitting") >= 8)
        {
            return BrowserMediaResponse.Error(503, "unavailable");
        }

        string gid = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
        Probe probe = new(request.Id, gid, fingerprint, source.Kind, source.Title, DateTimeOffset.UtcNow + ProbeLease);
        _probes.Add(request.Id, probe);
        setProbeHidden(gid, true);
        probe.Initialization = InitializeAsync(probe, source);
        _ = ExpireAsync(probe);
        return Snapshot(probe);
    }

    private async Task InitializeAsync(Probe probe, Source source)
    {
        try
        {
            (string directory, int splitCount) = getDestination();
            await rpc.AddUriAsync(source.Url, null, directory, splitCount, requestOptions: new()
            {
                ["gid"] = probe.Gid,
                ["media"] = probe.Kind,
                ["media-pause-after-probe"] = "true",
                ["media-request-contexts"] = JsonSerializer.Serialize(source.RequestContexts, Json),
                ["check-certificate"] = "true"
            });
        }
        catch
        {
            if (probe.State == "probing")
            {
                probe.Fail("probe_failed");
            }
        }
    }

    private async Task<BrowserMediaResponse> ReadProbeAsync(Probe probe)
    {
        if (probe.State != "probing" || !probe.Initialization.IsCompleted)
        {
            return Snapshot(probe);
        }

        Aria2TaskStatus current = await rpc.TellStatusAsync(probe.Gid);
        if (probe.State == "probing")
        {
            if (current.Status is "error" or "removed" || current.Media?.State == "error")
            {
                probe.Fail(current.Media?.ErrorCode is "protected_media" or "authentication_required" or "unsupported_source"
                    ? current.Media.ErrorCode : "probe_failed");
            }
            else if (current.Status == "paused" && current.Media is { State: "awaiting-selection" } media)
            {
                probe.Tracks = media.Tracks.Where(track => track.Type is "video" or "audio" or "muxed" or "subtitle")
                    .DistinctBy(track => track.Id).Take(256).ToArray();
                if (probe.Tracks.Length == 0)
                {
                    probe.Fail("unsupported_source");
                }
                else
                {
                    probe.IsLive = media.IsLive;
                    probe.Duration = media.IsLive ? null : PositiveNumber(media.Duration);
                    probe.State = "ready";
                }
            }
        }
        return Snapshot(probe);
    }

    private async Task<BrowserMediaResponse> SubmitAsync(Probe probe, Submission? submission)
    {
        if (submission?.Selection is not { } selection || submission.SubmissionId == Guid.Empty)
        {
            return BrowserMediaResponse.Error(400, "unsupported_selection");
        }
        if (probe.State is "submitting" or "submitted")
        {
            if (probe.Submission != submission)
            {
                return BrowserMediaResponse.Error(409, "conflict");
            }
            return probe.State == "submitted" ? Receipt(probe) : BrowserMediaResponse.Error(503, "unavailable");
        }
        if (probe.State != "ready" || !IsValidSelection(probe, selection))
        {
            return BrowserMediaResponse.Error(400, "unsupported_selection");
        }

        probe.State = "submitting";
        probe.Submission = submission;
        try
        {
            await rpc.StartProbedMediaAsync(probe.Gid, selection.VideoId ?? "none", selection.AudioId ?? "none",
                selection.SubtitleId ?? "none", selection.Format,
                recordTimeSeconds: probe.IsLive ? selection.RecordTimeSeconds : 0);
        }
        catch (Aria2RpcException ex) when (ex.FailureKind == Aria2RpcFailureKind.RpcRejected)
        {
            probe.State = "ready";
            return BrowserMediaResponse.Error(400, "unsupported_selection");
        }
        catch
        {
            probe.State = "ready";
            throw;
        }

        probe.State = "submitted";
        // The GID has already been committed. A refresh failure must not invalidate the receipt.
        _ = publishDownload(probe.Gid);
        return Receipt(probe);
    }

    private async Task<BrowserMediaResponse> CancelAsync(Probe probe)
    {
        if (probe.State == "submitted")
        {
            return BrowserMediaResponse.Ok(new { id = probe.Id, state = probe.State,
                submissionId = probe.Submission!.SubmissionId, gid = probe.Gid });
        }
        if (probe.State == "submitting")
        {
            return BrowserMediaResponse.Error(503, "unavailable");
        }
        if (probe.State != "cancelled")
        {
            probe.State = "cancelled";
            await RemoveProbeAsync(probe);
        }
        return BrowserMediaResponse.Ok(new { id = probe.Id, state = "cancelled" });
    }

    private async Task ExpireAsync(Probe probe)
    {
        await Task.Delay(ProbeLease);
        // Let a submission already in progress finish before releasing its probe.
        if (probe.State == "submitting")
        {
            await Task.Delay(TimeSpan.FromSeconds(30));
        }
        if (probe.State is not ("submitted" or "submitting" or "cancelled"))
        {
            probe.State = "cancelled";
            await RemoveProbeAsync(probe);
        }
        // Keep the expired ID and any receipt for the client's final retry window.
        await Task.Delay(TimeSpan.FromSeconds(30));
        _probes.Remove(probe.Id);
    }

    private async Task RemoveProbeAsync(Probe probe)
    {
        await probe.Initialization;
        try { await rpc.ForceRemoveAsync(probe.Gid); } catch (Aria2RpcException) { }
        try { await rpc.RemoveDownloadResultAsync(probe.Gid); } catch (Aria2RpcException) { }
        setProbeHidden(probe.Gid, false);
    }

    private static BrowserMediaResponse Receipt(Probe probe) =>
        BrowserMediaResponse.Ok(new { id = probe.Id, submissionId = probe.Submission!.SubmissionId, gid = probe.Gid });

    private static BrowserMediaResponse Snapshot(Probe probe)
    {
        long expiresAt = probe.ExpiresAt.ToUnixTimeMilliseconds();
        return BrowserMediaResponse.Ok(probe.State switch
        {
            "ready" => new { id = probe.Id, expiresAt, state = probe.State, presentation = Present(probe) },
            "failed" => new { id = probe.Id, expiresAt, state = probe.State, error = probe.Error },
            "submitting" => new { id = probe.Id, expiresAt, state = probe.State, submissionId = probe.Submission!.SubmissionId },
            "submitted" => new { id = probe.Id, expiresAt, state = probe.State,
                submissionId = probe.Submission!.SubmissionId, gid = probe.Gid },
            _ => (object)new { id = probe.Id, expiresAt, state = probe.State }
        });
    }

    private static object Present(Probe probe)
    {
        Aria2MediaTrack[] ordered = probe.Tracks.OrderByDescending(track => PositiveNumber(track.Bandwidth)).ToArray();
        Aria2MediaTrack? video = ordered.FirstOrDefault(track => track.Type is "video" or "muxed");
        string? audioId = video?.Type == "muxed" ? video.Id : ordered.FirstOrDefault(track => track.Type == "audio")?.Id;
        string? subtitleId = video is null && audioId is null ? ordered.FirstOrDefault(track => track.Type == "subtitle")?.Id : null;
        return new
        {
            kind = probe.Kind,
            title = probe.Title,
            live = probe.IsLive,
            durationMs = probe.Duration,
            size = (long?)null,
            tracks = probe.Tracks.Select(track => new
            {
                id = track.Id,
                type = track.Type,
                language = track.Language[..Math.Min(track.Language.Length, 64)],
                codec = track.Codec[..Math.Min(track.Codec.Length, 128)],
                width = PositiveNumber(track.Width) ?? 0,
                height = PositiveNumber(track.Height) ?? 0,
                bandwidth = PositiveNumber(track.Bandwidth) ?? 0,
                frameRate = double.TryParse(track.FrameRate, NumberStyles.Float, CultureInfo.InvariantCulture, out double rate) &&
                    rate is > 0 and <= 1000 ? rate : 0
            }),
            formats = new[] { "mp4", "mkv" },
            defaults = new { videoId = video?.Id, audioId, subtitleId, format = subtitleId is null ? "mp4" : "mkv", recordTimeSeconds = 0 }
        };
    }

    private static bool IsValidSelection(Probe probe, Selection selection)
    {
        Aria2MediaTrack[] tracks = probe.Tracks;
        Aria2MediaTrack? video = tracks.FirstOrDefault(track => track.Id == selection.VideoId);
        Aria2MediaTrack? audio = tracks.FirstOrDefault(track => track.Id == selection.AudioId);
        Aria2MediaTrack? subtitle = tracks.FirstOrDefault(track => track.Id == selection.SubtitleId);
        bool validRecordTime = probe.IsLive
            ? selection.RecordTimeSeconds is >= 0 and <= 31_536_000
            : selection.RecordTimeSeconds == 0;
        return selection.Format is "mp4" or "mkv" && validRecordTime &&
            selection.StartTimeSeconds is null or 0 && selection.EndTimeSeconds is null or 0 &&
            (selection.VideoId is null || video?.Type is "video" or "muxed") &&
            (selection.AudioId is null || audio?.Type is "audio" or "muxed") &&
            (selection.SubtitleId is null || subtitle?.Type == "subtitle") &&
            (video is not null || audio is not null || subtitle is not null) &&
            (video is null || audio is null || video.Id == audio.Id || (video.Type != "muxed" && audio.Type != "muxed"));
    }

    private static long? PositiveNumber(string value) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long number) &&
            number is > 0 and <= 9_007_199_254_740_991 ? number : null;

    private static bool IsHttpUrl(string? value) => value is { Length: > 0 and <= 16_384 } &&
        Uri.TryCreate(value, UriKind.Absolute, out Uri? uri) && uri.Scheme is "http" or "https" &&
        string.IsNullOrEmpty(uri.UserInfo);

    private static bool IsValidContext(RequestContext? context) =>
        context is not null && IsHttpUrl(context.Url) && context.Headers is { Length: <= 32 } &&
        context.Headers.All(header => header is not null && header.Name is { Length: > 0 and <= 128 } &&
            header.Value is { Length: <= 8192 } && !header.Name.Any(char.IsControl) && !header.Value.Any(char.IsControl)) &&
        context.Headers.Sum(header => Encoding.UTF8.GetByteCount(header.Name) + Encoding.UTF8.GetByteCount(header.Value)) <= 16 * 1024;

    private sealed record ProbeRequest(Guid Id, Source Source);
    private sealed record Source(string Url, string Kind, string Title, RequestContext[]? RequestContexts, JsonElement? Input);
    private sealed record RequestContext(string Url, Header[] Headers);
    private sealed record Header(string Name, string Value);
    private sealed record Submission(Guid SubmissionId, Selection Selection);
    private sealed record Selection(string? VideoId, string? AudioId, string? SubtitleId, string Format,
        int RecordTimeSeconds, int? StartTimeSeconds, int? EndTimeSeconds);

    private sealed record Probe(Guid Id, string Gid, string Fingerprint, string Kind, string Title, DateTimeOffset ExpiresAt)
    {
        public Task Initialization { get; set; } = Task.CompletedTask;
        public string State { get; set; } = "probing";
        public string Error { get; private set; } = string.Empty;
        public Aria2MediaTrack[] Tracks { get; set; } = [];
        public bool IsLive { get; set; }
        public long? Duration { get; set; }
        public Submission? Submission { get; set; }

        public void Fail(string error)
        {
            Error = error;
            State = "failed";
        }
    }
}
