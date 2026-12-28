using OmniDown.Services.Logging;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace OmniDown.Services.Rpc;

public sealed class Aria2RpcClient : IDisposable
{
    private readonly HttpClient _httpClient = new(new HttpClientHandler
    {
        UseProxy = false
    })
    {
        Timeout = TimeSpan.FromSeconds(8)
    };
    private readonly HttpClient _moveClient = new(new HttpClientHandler { UseProxy = false })
    {
        Timeout = TimeSpan.FromHours(6)
    };
    private Uri _endpoint = new("http://127.0.0.1:16801/jsonrpc");
    private string _secret = string.Empty;
    private int _nextRequestId;
    private bool? _supportsEd2k;
    private bool _supportsMulticall = true;

    public string Endpoint => _endpoint.ToString();

    public void Configure(int rpcPort, string rpcSecret)
    {
        _endpoint = new Uri($"http://127.0.0.1:{rpcPort}/jsonrpc");
        _secret = rpcSecret;
        _supportsEd2k = null;
        AppLogger.Info("Aria2Rpc", $"configured endpoint={_endpoint} secretSet={!string.IsNullOrWhiteSpace(_secret)}");
    }

    public Task PingAsync(CancellationToken cancellationToken = default)
    {
        return SendAsync<object>("aria2.getVersion", [], cancellationToken);
    }

    public Task<Aria2VersionInfo> GetVersionAsync(CancellationToken cancellationToken = default)
    {
        return SendAsync<Aria2VersionInfo>("aria2.getVersion", [], cancellationToken);
    }

    public async Task<bool> SupportsEd2kAsync(CancellationToken cancellationToken = default)
    {
        if (_supportsEd2k.HasValue)
        {
            return _supportsEd2k.Value;
        }

        Aria2VersionInfo version = await GetVersionAsync(cancellationToken);
        _supportsEd2k = version.EnabledFeatures.Any(feature =>
            feature.Contains("ed2k", StringComparison.OrdinalIgnoreCase));
        return _supportsEd2k.Value;
    }

    public Task<string> StartEd2kSearchAsync(
        string keyword,
        Dictionary<string, string> options,
        CancellationToken cancellationToken = default)
    {
        return SendAsync<string>("aria2.ed2kSearch", [keyword.Trim(), options], cancellationToken);
    }

    public Task<Aria2Ed2kSearchResults> GetEd2kSearchResultsAsync(
        string gid,
        CancellationToken cancellationToken = default)
    {
        return SendAsync<Aria2Ed2kSearchResults>("aria2.getEd2kSearchResults", [gid], cancellationToken);
    }

    public Task RemoveEd2kSearchAsync(string gid, CancellationToken cancellationToken = default)
    {
        return SendAsync<string>("aria2.removeEd2kSearch", [gid], cancellationToken);
    }

    public Task<JsonElement> ProbeAsync(string uri, Dictionary<string, object>? options = null)
    {
        return SendAsync<JsonElement>("aria2.probe", [uri, options ?? []], CancellationToken.None);
    }

    public Task<string> MoveDownloadAsync(string gid, string directory)
    {
        return SendAsync<string>("aria2.moveDownload", [gid, directory], CancellationToken.None, _moveClient);
    }

    public Task<Aria2TaskStatus> TellStatusAsync(string gid, CancellationToken cancellationToken = default)
    {
        return SendAsync<Aria2TaskStatus>("aria2.tellStatus", [gid, TaskKeys], cancellationToken);
    }

    public Task<string> RetryMediaAsync(string gid, CancellationToken cancellationToken)
    {
        return SendAsync<string>("aria2.retryMedia", [gid], cancellationToken);
    }

    public Task<string> FinishMediaAsync(string gid, CancellationToken cancellationToken = default)
    {
        return SendAsync<string>("aria2.finishMedia", [gid], cancellationToken);
    }

    internal async Task<Aria2BtPeer[]> GetBtPeersAsync(string gid) =>
        (await SendAsync<JsonElement>("aria2.getPeers", [gid], CancellationToken.None)).Deserialize<Aria2BtPeer[]>() ?? [];

    internal async Task<Aria2BtTracker[]> GetBtTrackersAsync(string gid) =>
        (await SendAsync<JsonElement>("aria2.getBtTrackers", [gid], CancellationToken.None)).Deserialize<Aria2BtTracker[]>() ?? [];

    internal Task<string> ReplaceBtTrackersAsync(string gid, Aria2BtTrackerConfig[] trackers) =>
        SendAsync<string>("aria2.replaceBtTrackers", [gid, JsonSerializer.SerializeToElement(trackers)], CancellationToken.None);

    internal Task<string> ReplaceBtWebSeedsAsync(string gid, string[] urls) =>
        SendAsync<string>("aria2.replaceBtWebSeeds", [gid, urls], CancellationToken.None);

    public Task<JsonElement> ChangeUriAsync(string gid, string[] oldUris, string replacementUri)
    {
        return SendAsync<JsonElement>("aria2.changeUri", [gid, 1, oldUris, new[] { replacementUri }], CancellationToken.None);
    }

    public Task<string> AddUriAsync(
        string uri,
        string? outputFileName,
        string directory,
        int splitCount,
        string? referer = null,
        string? cookie = null,
        CancellationToken cancellationToken = default,
        Dictionary<string, object>? requestOptions = null,
        bool requireExistingPath = false)
    {
        Dictionary<string, object> options = requestOptions is null ? [] : new(requestOptions);
        options["dir"] = directory;
        options["split"] = Math.Clamp(splitCount, 1, 256).ToString(CultureInfo.InvariantCulture);
        options["continue"] = requireExistingPath ? "false" : "true";
        if (requireExistingPath)
        {
            // aria2-next 3.1 verifies its persisted length and validators before
            // resuming with continue=false. An unmatched existing file is kept.
            options["allow-overwrite"] = "false";
            options["auto-file-renaming"] = "false";
            options["media"] = "file";
        }

        if (!string.IsNullOrWhiteSpace(outputFileName))
        {
            options["out"] = outputFileName.Trim();
        }

        string sanitizedReferer = SanitizeHeaderValue(referer);
        if (!string.IsNullOrWhiteSpace(sanitizedReferer))
        {
            options["referer"] = sanitizedReferer;
        }

        string sanitizedCookie = SanitizeHeaderValue(cookie);
        if (!string.IsNullOrWhiteSpace(sanitizedCookie))
        {
            options["header"] = $"Cookie: {sanitizedCookie}";
        }

        return SendAsync<string>("aria2.addUri", [new[] { uri }, options], cancellationToken);
    }

    public async Task<string> AddTorrentAsync(
        byte[] torrentBytes,
        string directory,
        int splitCount,
        IReadOnlyList<int> selectedFileIndexes,
        CancellationToken cancellationToken = default)
    {
        Dictionary<string, string> options = new()
        {
            ["dir"] = directory,
            ["split"] = Math.Clamp(splitCount, 1, 256).ToString(CultureInfo.InvariantCulture),
            ["continue"] = "true"
        };

        if (selectedFileIndexes.Count > 0)
        {
            options["select-file"] = string.Join(",", selectedFileIndexes);
        }

        string torrent = Convert.ToBase64String(torrentBytes);
        return await SendAsync<string>("aria2.addTorrent", [torrent, Array.Empty<string>(), options], cancellationToken);
    }

    public sealed record Aria2RefreshBatch(
        IReadOnlyList<Aria2TaskStatus> Active,
        IReadOnlyList<Aria2TaskStatus> Waiting,
        IReadOnlyList<Aria2TaskStatus> Stopped,
        Aria2GlobalStat Stat);

    public async Task<Aria2RefreshBatch> GetRefreshBatchAsync(CancellationToken cancellationToken = default)
    {
        if (_supportsMulticall)
        {
            try
            {
                return await SendRefreshMulticallAsync(cancellationToken);
            }
            catch (Aria2RpcException ex) when (ex.FailureKind == Aria2RpcFailureKind.RpcRejected)
            {
                _supportsMulticall = false;
                AppLogger.Info("Aria2Rpc", "system.multicall unsupported by active engine; falling back to sequential RPC calls.");
            }
        }

        IReadOnlyList<Aria2TaskStatus> active = await TellActiveAsync(cancellationToken);
        IReadOnlyList<Aria2TaskStatus> waiting = await TellWaitingAsync(cancellationToken);
        IReadOnlyList<Aria2TaskStatus> stopped = await TellStoppedAsync(cancellationToken);
        Aria2GlobalStat stat = await GetGlobalStatAsync(cancellationToken);
        return new Aria2RefreshBatch(active, waiting, stopped, stat);
    }

    private async Task<Aria2RefreshBatch> SendRefreshMulticallAsync(CancellationToken cancellationToken)
    {
        string id = Interlocked.Increment(ref _nextRequestId).ToString();
        using MemoryStream stream = new();
        using (Utf8JsonWriter writer = new(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("jsonrpc", "2.0");
            writer.WriteString("id", id);
            writer.WriteString("method", "system.multicall");
            writer.WritePropertyName("params");
            writer.WriteStartArray();
            writer.WriteStartArray();

            WriteMulticallItem(writer, "aria2.tellActive", [TaskKeys]);
            WriteMulticallItem(writer, "aria2.tellWaiting", [0, 200, TaskKeys]);
            WriteMulticallItem(writer, "aria2.tellStopped", [0, 200, TaskKeys]);
            WriteMulticallItem(writer, "aria2.getGlobalStat", []);

            writer.WriteEndArray();
            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        string payload = Encoding.UTF8.GetString(stream.ToArray());
        using StringContent content = new(payload, Encoding.UTF8, "application/json");
        HttpResponseMessage response;
        try
        {
            response = await _httpClient.PostAsync(_endpoint, content, cancellationToken);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new Aria2RpcException(
                Aria2RpcFailureKind.Timeout,
                $"aria2 RPC method system.multicall timed out after {_httpClient.Timeout.TotalSeconds:0} seconds.",
                ex);
        }
        catch (HttpRequestException ex)
        {
            throw new Aria2RpcException(
                Aria2RpcFailureKind.Unavailable,
                $"aria2 RPC method system.multicall could not reach {_endpoint}: {FormatRequestError(ex)}",
                ex);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                string responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
                throw new Aria2RpcException(
                    Aria2RpcFailureKind.HttpError,
                    $"aria2 RPC method system.multicall returned HTTP {(int)response.StatusCode}: {TruncateResponseBody(responseBody)}",
                    httpStatusCode: response.StatusCode);
            }

            await using Stream responseStream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using JsonDocument rpcResponse = await JsonDocument.ParseAsync(responseStream, cancellationToken: cancellationToken);
            JsonElement root = rpcResponse.RootElement;
            if (root.TryGetProperty("error", out JsonElement error) && error.ValueKind == JsonValueKind.Object)
            {
                throw new Aria2RpcException(
                    Aria2RpcFailureKind.RpcRejected,
                    $"aria2 RPC error {TryGetInt32(error, "code")}: {TryGetString(error, "message")}",
                    rpcCode: TryGetInt32(error, "code"));
            }

            if (!root.TryGetProperty("result", out JsonElement result) ||
                result.ValueKind != JsonValueKind.Array ||
                result.GetArrayLength() < 4)
            {
                throw new Aria2RpcException(
                    Aria2RpcFailureKind.InvalidResponse,
                    "aria2 system.multicall response did not include 4 result items.");
            }

            IReadOnlyList<Aria2TaskStatus> active = ReadResult<IReadOnlyList<Aria2TaskStatus>>(UnwrapMulticallItem(result[0]));
            IReadOnlyList<Aria2TaskStatus> waiting = ReadResult<IReadOnlyList<Aria2TaskStatus>>(UnwrapMulticallItem(result[1]));
            IReadOnlyList<Aria2TaskStatus> stopped = ReadResult<IReadOnlyList<Aria2TaskStatus>>(UnwrapMulticallItem(result[2]));
            Aria2GlobalStat stat = ReadResult<Aria2GlobalStat>(UnwrapMulticallItem(result[3]));
            return new Aria2RefreshBatch(active, waiting, stopped, stat);
        }
    }

    private void WriteMulticallItem(Utf8JsonWriter writer, string method, object[] methodParameters)
    {
        writer.WriteStartObject();
        writer.WriteString("methodName", method);
        writer.WritePropertyName("params");
        writer.WriteStartArray();
        if (!string.IsNullOrWhiteSpace(_secret))
        {
            writer.WriteStringValue($"token:{_secret}");
        }

        foreach (object p in methodParameters)
        {
            WriteParameter(writer, p);
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static JsonElement UnwrapMulticallItem(JsonElement item)
    {
        if (item.ValueKind == JsonValueKind.Array && item.GetArrayLength() > 0)
        {
            return item[0];
        }

        if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("code", out _))
        {
            throw new Aria2RpcException(
                Aria2RpcFailureKind.RpcRejected,
                $"aria2 multicall item error {TryGetInt32(item, "code")}: {TryGetString(item, "message")}",
                rpcCode: TryGetInt32(item, "code"));
        }

        throw new Aria2RpcException(Aria2RpcFailureKind.InvalidResponse, "Unexpected multicall item payload.");
    }

    public Task<IReadOnlyList<Aria2TaskStatus>> TellActiveAsync(CancellationToken cancellationToken = default)
    {
        return SendAsync<IReadOnlyList<Aria2TaskStatus>>("aria2.tellActive", [TaskKeys], cancellationToken);
    }

    public Task<IReadOnlyList<Aria2TaskStatus>> TellWaitingAsync(CancellationToken cancellationToken = default)
    {
        return SendAsync<IReadOnlyList<Aria2TaskStatus>>("aria2.tellWaiting", [0, 200, TaskKeys], cancellationToken);
    }

    public Task<IReadOnlyList<Aria2TaskStatus>> TellStoppedAsync(CancellationToken cancellationToken = default)
    {
        return SendAsync<IReadOnlyList<Aria2TaskStatus>>("aria2.tellStopped", [0, 200, TaskKeys], cancellationToken);
    }

    public Task<Aria2GlobalStat> GetGlobalStatAsync(CancellationToken cancellationToken = default)
    {
        return SendAsync<Aria2GlobalStat>("aria2.getGlobalStat", [], cancellationToken);
    }

    public Task ChangeGlobalOptionAsync(
        Dictionary<string, string> options,
        CancellationToken cancellationToken = default)
    {
        return SendAsync<string>("aria2.changeGlobalOption", [options], cancellationToken);
    }

    public Task<Dictionary<string, string>> GetGlobalOptionAsync(
        CancellationToken cancellationToken = default)
    {
        return SendAsync<Dictionary<string, string>>("aria2.getGlobalOption", [], cancellationToken);
    }

    public Task ChangeOptionAsync(
        string gid,
        Dictionary<string, string> options,
        CancellationToken cancellationToken = default)
    {
        return SendAsync<string>("aria2.changeOption", [gid, options], cancellationToken);
    }

    public Task<Dictionary<string, string>> GetOptionAsync(
        string gid,
        CancellationToken cancellationToken = default)
    {
        return SendAsync<Dictionary<string, string>>("aria2.getOption", [gid], cancellationToken);
    }

    public Task ForcePauseAllAsync(CancellationToken cancellationToken = default)
    {
        return SendAsync<string>("aria2.forcePauseAll", [], cancellationToken);
    }

    public Task UnpauseAllAsync(CancellationToken cancellationToken = default)
    {
        return SendAsync<string>("aria2.unpauseAll", [], cancellationToken);
    }

    public Task PauseAsync(string gid, CancellationToken cancellationToken = default)
    {
        return SendAsync<string>("aria2.pause", [gid], cancellationToken);
    }

    public Task ForcePauseAsync(string gid, CancellationToken cancellationToken = default)
    {
        return SendAsync<object>("aria2.forcePause", [gid], cancellationToken);
    }

    internal async Task StartProbedMediaAsync(
        string gid, string video, string audio, string subtitles, string container,
        Dictionary<string, string>? options = null, int recordTimeSeconds = 0)
    {
        options ??= new();
        options["media-video"] = video;
        options["media-audio"] = audio;
        options["media-subtitles"] = subtitles;
        options["media-format"] = container;
        if (recordTimeSeconds > 0)
        {
            options["media-record-time"] = Math.Clamp(recordTimeSeconds, 0, 31_536_000).ToString(CultureInfo.InvariantCulture);
        }
        options["media-pause-after-probe"] = "false";
        await ChangeOptionAsync(gid, options);
        await UnpauseAsync(gid);
    }

    public Task UnpauseAsync(string gid, CancellationToken cancellationToken = default)
    {
        return SendAsync<string>("aria2.unpause", [gid], cancellationToken);
    }

    public Task RemoveAsync(string gid, CancellationToken cancellationToken = default)
    {
        return SendAsync<string>("aria2.remove", [gid], cancellationToken);
    }

    public Task ForceRemoveAsync(string gid, CancellationToken cancellationToken = default)
    {
        return SendAsync<string>("aria2.forceRemove", [gid], cancellationToken);
    }

    public Task RemoveDownloadResultAsync(string gid, CancellationToken cancellationToken = default)
    {
        return SendAsync<string>("aria2.removeDownloadResult", [gid], cancellationToken);
    }

    public Task SaveSessionAsync(CancellationToken cancellationToken = default)
    {
        return SendAsync<string>("aria2.saveSession", [], cancellationToken);
    }

    public Task ShutdownAsync(CancellationToken cancellationToken = default)
    {
        return SendAsync<string>("aria2.shutdown", [], cancellationToken);
    }

    public void Dispose()
    {
        _httpClient.Dispose();
        _moveClient.Dispose();
    }

    private async Task<T> SendAsync<T>(
        string method,
        object[] methodParameters,
        CancellationToken cancellationToken,
        HttpClient? client = null)
    {
        client ??= _httpClient;
        List<object> parameters = [];
        if (!string.IsNullOrWhiteSpace(_secret))
        {
            parameters.Add($"token:{_secret}");
        }

        parameters.AddRange(methodParameters);

        string payload = BuildPayload(
            Interlocked.Increment(ref _nextRequestId).ToString(),
            method,
            parameters);
        using StringContent content = new(payload, Encoding.UTF8, "application/json");
        HttpResponseMessage response;
        bool noisyPollingMethod = IsNoisyPollingMethod(method);
        if (!noisyPollingMethod)
        {
            AppLogger.Debug("Aria2Rpc", $"request method={method} endpoint={_endpoint}");
        }

        try
        {
            response = await client.PostAsync(_endpoint, content, cancellationToken);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            AppLogger.Warning("Aria2Rpc", $"timeout method={method} seconds={client.Timeout.TotalSeconds:0}");
            throw new Aria2RpcException(
                Aria2RpcFailureKind.Timeout,
                $"aria2 RPC method {method} timed out after {client.Timeout.TotalSeconds:0} seconds.",
                ex);
        }
        catch (HttpRequestException ex)
        {
            AppLogger.Warning("Aria2Rpc", $"unreachable method={method} endpoint={_endpoint} reason={FormatRequestError(ex)}");
            throw new Aria2RpcException(
                Aria2RpcFailureKind.Unavailable,
                $"aria2 RPC method {method} could not reach {_endpoint}: {FormatRequestError(ex)}",
                ex);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                string responseBody = await response.Content.ReadAsStringAsync(cancellationToken);
                string detail = string.IsNullOrWhiteSpace(responseBody)
                    ? response.ReasonPhrase ?? "No response body."
                    : TruncateResponseBody(responseBody);
                AppLogger.Warning("Aria2Rpc", $"http-error method={method} status={(int)response.StatusCode} detail={detail}");
                throw new Aria2RpcException(
                    Aria2RpcFailureKind.HttpError,
                    $"aria2 RPC method {method} returned HTTP {(int)response.StatusCode} ({response.ReasonPhrase}): {detail}",
                    httpStatusCode: response.StatusCode);
            }

            await using var responseStream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using JsonDocument rpcResponse = await JsonDocument.ParseAsync(responseStream, cancellationToken: cancellationToken);
            JsonElement root = rpcResponse.RootElement;
            if (root.ValueKind is not JsonValueKind.Object)
            {
                throw new Aria2RpcException(
                    Aria2RpcFailureKind.InvalidResponse,
                    "aria2 returned an empty RPC response.");
            }

            if (root.TryGetProperty("error", out JsonElement error) &&
                error.ValueKind is JsonValueKind.Object)
            {
                int code = TryGetInt32(error, "code");
                string message = TryGetString(error, "message");
                AppLogger.Warning("Aria2Rpc", $"rpc-error method={method} code={code} message={message}");
                throw new Aria2RpcException(
                    Aria2RpcFailureKind.RpcRejected,
                    $"aria2 RPC error {code}: {message}",
                    rpcCode: code);
            }

            if (!root.TryGetProperty("result", out JsonElement result))
            {
                throw new Aria2RpcException(
                    Aria2RpcFailureKind.InvalidResponse,
                    "aria2 RPC response did not include a result.");
            }

            T value = ReadResult<T>(result);
            if (!noisyPollingMethod)
            {
                AppLogger.Debug("Aria2Rpc", $"success method={method}");
            }

            return value;
        }
    }

    private static bool IsNoisyPollingMethod(string method)
    {
        return method is "aria2.tellActive" or "aria2.tellWaiting" or "aria2.tellStopped" or
            "aria2.getGlobalStat" or "aria2.getEd2kSearchResults";
    }

    private static string BuildPayload(string id, string method, IReadOnlyList<object> parameters)
    {
        using MemoryStream stream = new();
        using (Utf8JsonWriter writer = new(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("jsonrpc", "2.0");
            writer.WriteString("id", id);
            writer.WriteString("method", method);
            writer.WritePropertyName("params");
            writer.WriteStartArray();
            foreach (object parameter in parameters)
            {
                WriteParameter(writer, parameter);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void WriteParameter(Utf8JsonWriter writer, object parameter)
    {
        switch (parameter)
        {
            case string value:
                writer.WriteStringValue(value);
                break;
            case int value:
                writer.WriteNumberValue(value);
                break;
            case JsonElement value:
                value.WriteTo(writer);
                break;
            case string[] values:
                writer.WriteStartArray();
                foreach (string value in values)
                {
                    writer.WriteStringValue(value);
                }

                writer.WriteEndArray();
                break;
            case Dictionary<string, string> options:
                writer.WriteStartObject();
                foreach (KeyValuePair<string, string> option in options)
                {
                    writer.WriteString(option.Key, option.Value);
                }

                writer.WriteEndObject();
                break;
            case Dictionary<string, object> options:
                writer.WriteStartObject();
                foreach (KeyValuePair<string, object> option in options)
                {
                    writer.WritePropertyName(option.Key);
                    WriteParameter(writer, option.Value);
                }

                writer.WriteEndObject();
                break;
            default:
                throw new NotSupportedException($"aria2 RPC parameter type {parameter.GetType().Name} is not supported.");
        }
    }

    private static T ReadResult<T>(JsonElement result)
    {
        Type resultType = typeof(T);
        if (resultType == typeof(JsonElement))
        {
            return (T)(object)result.Clone();
        }

        if (resultType == typeof(Aria2TaskStatus))
        {
            return (T)(object)ReadTaskStatus(result);
        }

        if (resultType == typeof(object))
        {
            return (T)(object)new object();
        }

        if (resultType == typeof(string))
        {
            return (T)(object)(result.GetString() ?? string.Empty);
        }

        if (resultType == typeof(Aria2GlobalStat))
        {
            return (T)(object)new Aria2GlobalStat
            {
                DownloadSpeed = TryGetString(result, "downloadSpeed"),
                UploadSpeed = TryGetString(result, "uploadSpeed"),
                NumActive = TryGetString(result, "numActive"),
                NumWaiting = TryGetString(result, "numWaiting"),
                NumStopped = TryGetString(result, "numStopped"),
                NumStoppedTotal = TryGetString(result, "numStoppedTotal")
            };
        }

        if (resultType == typeof(Aria2VersionInfo) || resultType == typeof(Aria2Ed2kSearchResults))
        {
            T? model = JsonSerializer.Deserialize<T>(result.GetRawText());
            return model ?? throw new NotSupportedException($"aria2 RPC result type {resultType.Name} could not be read.");
        }

        if (resultType == typeof(IReadOnlyList<Aria2TaskStatus>))
        {
            List<Aria2TaskStatus> tasks = [];
            foreach (JsonElement item in result.EnumerateArray())
            {
                tasks.Add(ReadTaskStatus(item));
            }

            return (T)(object)tasks;
        }

        if (resultType == typeof(Dictionary<string, string>))
        {
            Dictionary<string, string> options = new(StringComparer.OrdinalIgnoreCase);
            foreach (JsonProperty property in result.EnumerateObject())
            {
                options[property.Name] = property.Value.ValueKind == JsonValueKind.String
                    ? property.Value.GetString() ?? string.Empty
                    : property.Value.ToString();
            }

            return (T)(object)options;
        }

        throw new NotSupportedException($"aria2 RPC result type {resultType.Name} is not supported.");
    }

    private static Aria2TaskStatus ReadTaskStatus(JsonElement item)
    {
        return new Aria2TaskStatus
        {
            Gid = TryGetString(item, "gid"),
            Status = TryGetString(item, "status"),
            TotalLength = TryGetString(item, "totalLength"),
            CompletedLength = TryGetString(item, "completedLength"),
            DownloadSpeed = TryGetString(item, "downloadSpeed"),
            Connections = TryGetString(item, "connections"),
            PieceCount = TryGetString(item, "numPieces"),
            UploadSpeed = TryGetString(item, "uploadSpeed"),
            UploadLength = TryGetString(item, "uploadLength"),
            Seeder = TryGetString(item, "seeder"),
            ErrorCode = TryGetString(item, "errorCode"),
            ErrorMessage = TryGetString(item, "errorMessage"),
            BitTorrent = item.TryGetProperty("bittorrent", out JsonElement bitTorrent) ? bitTorrent.Clone() : null,
            Ed2k = item.TryGetProperty("ed2k", out JsonElement ed2k) && ed2k.ValueKind == JsonValueKind.Object
                ? JsonSerializer.Deserialize<Ed2kTaskInfo>(ed2k.GetRawText())
                : null,
            Media = item.TryGetProperty("media", out JsonElement media) && media.ValueKind == JsonValueKind.Object
                ? JsonSerializer.Deserialize<Aria2MediaStatus>(media)
                : null,
            Directory = TryGetString(item, "dir"),
            Files = ReadFiles(item)
        };
    }

    private static IReadOnlyList<Aria2FileStatus> ReadFiles(JsonElement item)
    {
        if (!item.TryGetProperty("files", out JsonElement files) ||
            files.ValueKind is not JsonValueKind.Array)
        {
            return [];
        }

        List<Aria2FileStatus> result = [];
        foreach (JsonElement file in files.EnumerateArray())
        {
            result.Add(new Aria2FileStatus
            {
                Index = TryGetString(file, "index"),
                Length = TryGetString(file, "length"),
                CompletedLength = TryGetString(file, "completedLength"),
                Selected = TryGetString(file, "selected"),
                Priority = TryGetString(file, "priority"),
                Path = TryGetString(file, "path"),
                Uris = ReadUris(file)
            });
        }

        return result;
    }

    private static IReadOnlyList<Aria2UriStatus> ReadUris(JsonElement file)
    {
        if (!file.TryGetProperty("uris", out JsonElement uris) ||
            uris.ValueKind is not JsonValueKind.Array)
        {
            return [];
        }

        List<Aria2UriStatus> result = [];
        foreach (JsonElement uri in uris.EnumerateArray())
        {
            result.Add(new Aria2UriStatus
            {
                Status = TryGetString(uri, "status"),
                Uri = TryGetString(uri, "uri")
            });
        }

        return result;
    }

    private static string TryGetString(JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out JsonElement property) && property.ValueKind is JsonValueKind.String
            ? property.GetString() ?? string.Empty
            : string.Empty;
    }

    private static string SanitizeHeaderValue(string? value)
    {
        return string.IsNullOrWhiteSpace(value)
            ? string.Empty
            : value.Replace("\r", string.Empty).Replace("\n", string.Empty).Trim();
    }

    private static int TryGetInt32(JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out JsonElement property) && property.TryGetInt32(out int value)
            ? value
            : 0;
    }

    private static string FormatRequestError(HttpRequestException exception)
    {
        if (exception.InnerException is SocketException socketException)
        {
            return $"{socketException.SocketErrorCode} ({socketException.Message})";
        }

        return exception.InnerException?.Message ?? exception.Message;
    }

    private static string TruncateResponseBody(string responseBody)
    {
        string normalized = responseBody
            .Replace("\r", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal)
            .Trim();

        const int maxLength = 500;
        return normalized.Length <= maxLength
            ? normalized
            : normalized[..maxLength] + "...";
    }

    private static readonly string[] TaskKeys =
    [
        "gid",
        "status",
        "totalLength",
        "completedLength",
        "downloadSpeed",
        "connections",
        "numPieces",
        "uploadSpeed",
        "uploadLength",
        "seeder",
        "bittorrent",
        "ed2k",
        "media",
        "dir",
        "files"
    ];

}
