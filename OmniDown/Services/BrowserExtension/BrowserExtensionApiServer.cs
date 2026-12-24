namespace OmniDown.Services.BrowserExtension;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Windows.System.UserProfile;
using Windows.UI.ViewManagement;

internal sealed class BrowserExtensionApiServer : IDisposable
{
    internal const string Product = "omnidown";
    private const int MaxRequestBodyBytes = 1024 * 1024;
    private readonly Func<BrowserExtensionAddRequest, Task<BrowserExtensionAddResponse>> _addHandler;
    private readonly Func<Task<BrowserExtensionStatResponse>> _statHandler;
    private readonly Func<Task<BrowserExtensionActionResponse>> _pauseAllHandler;
    private readonly Func<Task<BrowserExtensionActionResponse>> _resumeAllHandler;
    private readonly Func<Task<BrowserExtensionTasksResponse>> _tasksHandler;
    private readonly Func<string, string, Task<BrowserExtensionActionResponse>> _taskActionHandler;
    private readonly Func<BrowserExtensionVersionResponse> _versionProvider;
    private readonly Func<string, string, string, Task<BrowserMediaResponse>>? _mediaHandler;
    private TcpListener? _listener;
    private CancellationTokenSource? _cancellation;
    private Task? _acceptTask;
    private int _port;
    private string _secret = string.Empty;

    public BrowserExtensionApiServer(
        Func<BrowserExtensionAddRequest, Task<BrowserExtensionAddResponse>> addHandler,
        Func<Task<BrowserExtensionStatResponse>> statHandler,
        Func<Task<BrowserExtensionActionResponse>> pauseAllHandler,
        Func<Task<BrowserExtensionActionResponse>> resumeAllHandler,
        Func<BrowserExtensionVersionResponse> versionProvider,
        Func<Task<BrowserExtensionTasksResponse>> tasksHandler,
        Func<string, string, Task<BrowserExtensionActionResponse>> taskActionHandler,
        Func<string, string, string, Task<BrowserMediaResponse>>? mediaHandler = null)
    {
        _addHandler = addHandler;
        _statHandler = statHandler;
        _pauseAllHandler = pauseAllHandler;
        _resumeAllHandler = resumeAllHandler;
        _versionProvider = versionProvider;
        _tasksHandler = tasksHandler;
        _taskActionHandler = taskActionHandler;
        _mediaHandler = mediaHandler;
    }

    public bool IsRunning => _listener is not null;

    public int Port => _port;

    public void Start(int port, string secret)
    {
        Stop();

        _port = Math.Clamp(port, 1024, 65535);
        _secret = secret.Trim();
        _cancellation = new CancellationTokenSource();
        _listener = new TcpListener(IPAddress.Loopback, _port);
        _listener.Start();
        _acceptTask = AcceptLoopAsync(_cancellation.Token);
    }

    public void Stop()
    {
        _cancellation?.Cancel();
        _listener?.Stop();
        _listener = null;
        _acceptTask = null;
        _cancellation?.Dispose();
        _cancellation = null;
    }

    public void Dispose()
    {
        Stop();
    }

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested && _listener is not null)
        {
            TcpClient? client = null;
            try
            {
                client = await _listener.AcceptTcpClientAsync(cancellationToken);
                _ = Task.Run(() => HandleClientAsync(client, cancellationToken), cancellationToken);
            }
            catch (OperationCanceledException)
            {
                client?.Dispose();
                break;
            }
            catch (ObjectDisposedException)
            {
                client?.Dispose();
                break;
            }
            catch
            {
                client?.Dispose();
            }
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken cancellationToken)
    {
        await using NetworkStream stream = client.GetStream();
        using StreamReader reader = new(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        client.ReceiveTimeout = 5000;
        client.SendTimeout = 5000;

        BrowserExtensionHttpRequest? request = null;
        try
        {
            request = await ReadRequestAsync(reader, cancellationToken);
            if (request is null)
            {
                await WriteJsonAsync(stream, 400, null, new { error = "invalid_request" }, cancellationToken);
                return;
            }

            if (request.Method == "OPTIONS")
            {
                await WriteJsonAsync(stream, 204, request.Origin, null, cancellationToken);
                return;
            }

            if (_mediaHandler is not null && request.Path.StartsWith("/media/v2/", StringComparison.Ordinal))
            {
                BrowserMediaResponse response = string.IsNullOrEmpty(_secret) ||
                    !ValidateBearerToken(request.Authorization) ||
                    (!string.IsNullOrEmpty(request.Origin) && !IsAllowedExtensionOrigin(request.Origin))
                    ? BrowserMediaResponse.Error(401, "unavailable")
                    : await _mediaHandler(request.Method, request.Path, request.Body);
                await WriteJsonAsync(stream, response.StatusCode, request.Origin, response.Payload, cancellationToken);
                return;
            }

            switch ((request.Method, request.Path))
            {
                case ("GET", "/ping"):
                    await WriteJsonAsync(stream, 200, request.Origin, new { product = Product, status = "ok", version = _versionProvider().App }, cancellationToken);
                    return;
                case ("GET", "/downloads/capabilities"):
                    await HandleAuthorizedAsync(stream, request, () => Task.FromResult(new { product = Product, protocolVersion = 3 }), cancellationToken);
                    return;
                case ("GET", "/version"):
                    await WriteJsonAsync(stream, 200, request.Origin, _versionProvider(), cancellationToken);
                    return;
                case ("GET", "/ui-preferences") when string.IsNullOrEmpty(request.Origin) || IsAllowedExtensionOrigin(request.Origin):
                    await HandleAuthorizedAsync(stream, request, () => Task.FromResult(ReadWindowsUiPreferences()), cancellationToken);
                    return;
                case ("POST", "/add"):
                    await HandleAuthorizedAsync(stream, request, () => HandleAddAsync(request.Body, cancellationToken), cancellationToken);
                    return;
                case ("GET", "/stat"):
                    await HandleAuthorizedAsync(stream, request, _statHandler, cancellationToken);
                    return;
                case ("GET", "/tasks"):
                    await HandleAuthorizedAsync(stream, request, _tasksHandler, cancellationToken);
                    return;
                case ("POST", "/pause-all"):
                    await HandleAuthorizedAsync(stream, request, _pauseAllHandler, cancellationToken);
                    return;
                case ("POST", "/resume-all"):
                    await HandleAuthorizedAsync(stream, request, _resumeAllHandler, cancellationToken);
                    return;
                default:
                    if (request.Method == "POST" && request.Path.Split('/') is ["", "tasks", string gid, "pause" or "resume" or "reveal"] &&
                        gid.Length == 16 && Array.TrueForAll(gid.ToCharArray(), Uri.IsHexDigit))
                    {
                        string action = request.Path[(request.Path.LastIndexOf('/') + 1)..];
                        await HandleAuthorizedAsync(stream, request, () => _taskActionHandler(gid, action), cancellationToken);
                        return;
                    }

                    await WriteJsonAsync(stream, 404, request.Origin, new { error = "not_found" }, cancellationToken);
                    return;
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            await WriteJsonAsync(stream, 500, request?.Origin, new { error = ex.Message }, CancellationToken.None);
        }
        finally
        {
            client.Dispose();
        }
    }

    private static object ReadWindowsUiPreferences()
    {
        UISettings settings = new();
        var foreground = settings.GetColorValue(UIColorType.Foreground);
        var accent = settings.GetColorValue(UIColorType.Accent);
        // Windows uses a light foreground in dark mode.
        bool dark = (5 * foreground.G + 2 * foreground.R + foreground.B) > (8 * 128);
        return new
        {
            product = Product,
            theme = dark ? "dark" : "light",
            accent = $"#{accent.R:X2}{accent.G:X2}{accent.B:X2}",
            languages = GlobalizationPreferences.Languages,
        };
    }

    private async Task HandleAuthorizedAsync<T>(
        NetworkStream stream,
        BrowserExtensionHttpRequest request,
        Func<Task<T>> handler,
        CancellationToken cancellationToken)
    {
        if (!ValidateBearerToken(request.Authorization))
        {
            await WriteJsonAsync(stream, 401, request.Origin, new { error = "unauthorized" }, cancellationToken);
            return;
        }

        T response = await handler();
        await WriteJsonAsync(stream, 200, request.Origin, response, cancellationToken);
    }

    private async Task<object> HandleAddAsync(string body, CancellationToken cancellationToken)
    {
        BrowserExtensionAddRequest? request = JsonSerializer.Deserialize<BrowserExtensionAddRequest>(
            body,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        if (request is null || string.IsNullOrWhiteSpace(request.Url))
        {
            return new BrowserExtensionAddResponse("error", null, "Missing url.");
        }

        BrowserExtensionAddResponse response = await _addHandler(request with
        {
            Url = request.Url.Trim(),
            FinalUrl = request.FinalUrl?.Trim(),
            Referer = request.Referer?.Trim(),
            Cookie = request.Cookie?.Trim(),
            Filename = request.Filename?.Trim()
        });
        if (!request.ConnectProtocol)
        {
            return response;
        }

        return response.Action switch
        {
            "queued" => new { action = "accepted" },
            "submitted" when !string.IsNullOrEmpty(response.Gid) => new { action = "added", gid = response.Gid },
            _ => new { action = "fallback", reason = "unconfirmed" }
        };
    }

    private bool ValidateBearerToken(string authorization)
    {
        if (string.IsNullOrEmpty(_secret))
        {
            return true;
        }

        return string.Equals(authorization, $"Bearer {_secret}", StringComparison.Ordinal);
    }

    private static async Task<BrowserExtensionHttpRequest?> ReadRequestAsync(
        StreamReader reader,
        CancellationToken cancellationToken)
    {
        string? requestLine = await reader.ReadLineAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(requestLine))
        {
            return null;
        }

        string[] requestParts = requestLine.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        if (requestParts.Length < 2)
        {
            return null;
        }

        string method = requestParts[0].Trim().ToUpperInvariant();
        string path = requestParts[1].Split('?', 2)[0].Trim();
        Dictionary<string, string> headers = await ReadHeadersAsync(reader, cancellationToken);
        string body = await ReadBodyAsync(reader, headers, cancellationToken);
        string authorization = headers.TryGetValue("Authorization", out string? value) ? value : string.Empty;
        string origin = headers.TryGetValue("Origin", out string? originValue) ? originValue : string.Empty;
        return new BrowserExtensionHttpRequest(method, path, authorization, origin, body);
    }

    private static async Task<Dictionary<string, string>> ReadHeadersAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        Dictionary<string, string> headers = new(StringComparer.OrdinalIgnoreCase);
        while (true)
        {
            string? line = await reader.ReadLineAsync(cancellationToken);
            if (line is null || line.Length == 0)
            {
                return headers;
            }

            int separatorIndex = line.IndexOf(':');
            if (separatorIndex <= 0)
            {
                continue;
            }

            headers[line[..separatorIndex].Trim()] = line[(separatorIndex + 1)..].Trim();
        }
    }

    private static async Task<string> ReadBodyAsync(
        StreamReader reader,
        IReadOnlyDictionary<string, string> headers,
        CancellationToken cancellationToken)
    {
        if (!headers.TryGetValue("Content-Length", out string? contentLengthText) ||
            !int.TryParse(contentLengthText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int contentLength) ||
            contentLength <= 0 || contentLength > MaxRequestBodyBytes)
        {
            return string.Empty;
        }

        StringBuilder body = new();
        char[] buffer = new char[4096];
        int remainingBytes = contentLength;
        while (remainingBytes > 0)
        {
            // Content-Length counts UTF-8 bytes. The reader supplies UTF-16 characters.
            int count = Math.Min(buffer.Length, Math.Max(1, remainingBytes / 3));
            int read = await reader.ReadAsync(buffer.AsMemory(0, count), cancellationToken);
            if (read <= 0)
            {
                break;
            }

            for (int i = 0; i < read; i++)
            {
                char character = buffer[i];
                remainingBytes -= character <= 0x7f ? 1 : character <= 0x7ff || char.IsSurrogate(character) ? 2 : 3;
            }
            body.Append(buffer, 0, read);
        }

        return remainingBytes == 0 ? body.ToString() : string.Empty;
    }

    private static async Task WriteJsonAsync(
        NetworkStream stream,
        int statusCode,
        string? origin,
        object? payload,
        CancellationToken cancellationToken)
    {
        string reason = statusCode switch
        {
            200 => "OK",
            204 => "No Content",
            400 => "Bad Request",
            401 => "Unauthorized",
            404 => "Not Found",
            409 => "Conflict",
            410 => "Gone",
            503 => "Service Unavailable",
            _ => "Internal Server Error"
        };
        string body = statusCode == 204 || payload is null
            ? string.Empty
            : JsonSerializer.Serialize(payload);
        byte[] bodyBytes = Encoding.UTF8.GetBytes(body);
        string corsOrigin = !string.IsNullOrWhiteSpace(origin) && IsAllowedExtensionOrigin(origin)
            ? $"Access-Control-Allow-Origin: {origin}\r\n"
            : string.Empty;
        string header =
            $"HTTP/1.1 {statusCode} {reason}\r\n" +
            corsOrigin +
            "Vary: Origin\r\n" +
            "Access-Control-Allow-Methods: GET, POST, OPTIONS\r\n" +
            "Access-Control-Allow-Headers: Content-Type, Authorization, X-OmniDown-Client\r\n" +
            (corsOrigin.Length > 0 ? "Access-Control-Allow-Private-Network: true\r\n" : string.Empty) +
            "Content-Type: application/json; charset=utf-8\r\n" +
            $"Content-Length: {bodyBytes.Length}\r\n" +
            "Connection: close\r\n\r\n";
        byte[] headerBytes = Encoding.ASCII.GetBytes(header);
        await stream.WriteAsync(headerBytes, cancellationToken);
        if (bodyBytes.Length > 0)
        {
            await stream.WriteAsync(bodyBytes, cancellationToken);
        }
    }

    private static bool IsAllowedExtensionOrigin(string? origin)
    {
        return origin?.StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase) == true ||
            origin?.StartsWith("moz-extension://", StringComparison.OrdinalIgnoreCase) == true;
    }

    private sealed record BrowserExtensionHttpRequest(
        string Method,
        string Path,
        string Authorization,
        string Origin,
        string Body);
}

internal sealed record BrowserMediaResponse(int StatusCode, object Payload)
{
    public static BrowserMediaResponse Ok(object payload) => new(200, payload);
    public static BrowserMediaResponse Error(int status, string code) => new(status, new { error = code });
}

internal sealed record BrowserExtensionAddRequest(
    [property: JsonPropertyName("url")] string Url,
    [property: JsonPropertyName("referer")] string? Referer,
    [property: JsonPropertyName("cookie")] string? Cookie,
    [property: JsonPropertyName("filename")] string? Filename,
    [property: JsonPropertyName("finalUrl")] string? FinalUrl = null,
    [property: JsonPropertyName("totalBytes")] long? TotalBytes = null,
    [property: JsonPropertyName("userAgent")] string? UserAgent = null,
    [property: JsonPropertyName("requestHeaders")] BrowserExtensionRequestHeader[]? RequestHeaders = null,
    [property: JsonPropertyName("verifiedHandoff")] bool VerifiedHandoff = false,
    [property: JsonPropertyName("verify")] bool? Verify = null,
    [property: JsonPropertyName("size")] long? Size = null,
    [property: JsonPropertyName("ack")] string? Ack = null)
{
    public bool ConnectProtocol => Ack == "early" || Verify.HasValue;
}

internal sealed record BrowserExtensionRequestHeader(string Name, string Value);

internal sealed record BrowserExtensionAddResponse(
    [property: JsonPropertyName("action")] string Action,
    [property: JsonPropertyName("gid")] string? Gid,
    [property: JsonPropertyName("message")] string? Message);

internal sealed record BrowserExtensionVersionResponse(
    [property: JsonPropertyName("app")] string App,
    [property: JsonPropertyName("engine")] string Engine,
    [property: JsonPropertyName("verifiedHandoff")] bool VerifiedHandoff);

internal sealed record BrowserExtensionStatResponse(
    [property: JsonPropertyName("downloadSpeed")] string DownloadSpeed,
    [property: JsonPropertyName("uploadSpeed")] string UploadSpeed,
    [property: JsonPropertyName("numActive")] string NumActive,
    [property: JsonPropertyName("numWaiting")] string NumWaiting,
    [property: JsonPropertyName("numStopped")] string NumStopped,
    [property: JsonPropertyName("numStoppedTotal")] string NumStoppedTotal);

internal sealed record BrowserExtensionActionResponse(
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("error"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Error);

internal sealed record BrowserExtensionTasksResponse(
    [property: JsonPropertyName("stat")] BrowserExtensionStatResponse Stat,
    [property: JsonPropertyName("tasks")] BrowserExtensionTaskSnapshot[] Tasks);

internal sealed record BrowserExtensionTaskSnapshot(
    [property: JsonPropertyName("gid")] string Gid,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("totalLength")] string TotalLength,
    [property: JsonPropertyName("completedLength")] string CompletedLength,
    [property: JsonPropertyName("downloadSpeed")] string DownloadSpeed);
