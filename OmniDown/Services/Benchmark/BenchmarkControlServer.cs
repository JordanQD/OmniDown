using Microsoft.UI.Dispatching;
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace OmniDown.Services.Benchmark;

internal sealed record BenchmarkHealthSnapshot(
    bool Ready,
    bool WindowVisible,
    long WindowHandle,
    int ProcessId,
    int? Aria2Pid,
    bool Aria2Running,
    int TaskCount,
    int VisibleTaskCount,
    double StartupReadyMs,
    double LastRestoreMs,
    string MemoryPolicy);

internal sealed record BenchmarkScrollMetrics(
    int Steps,
    int FramesRecorded,
    double TotalDurationMs,
    double MeanFrameMs,
    double P50FrameMs,
    double P95FrameMs,
    double P99FrameMs,
    double MaxFrameMs,
    int FramesOver16Ms,
    int FramesOver33Ms,
    double[] FrameIntervalsMs);

/// <summary>
/// Opt-in localhost HTTP control server activated ONLY when the environment
/// variable OMNIDOWN_BENCHMARK_PORT is set. Never starts during normal usage.
/// </summary>
internal sealed class BenchmarkControlServer : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly int _port;
    private readonly DispatcherQueue _dispatcherQueue;
    private readonly Func<BenchmarkHealthSnapshot> _getHealth;
    private readonly Func<Task> _hideAsync;
    private readonly Func<Task<double>> _showAndMeasureAsync;
    private readonly Func<int, Task<int>> _seedTasksAsync;
    private readonly Func<int, Task<BenchmarkScrollMetrics>> _scrollAndMeasureAsync;
    private readonly Func<string, int, Task<string[]>> _startDownloadsAsync;
    private readonly Action _requestExit;

    private HttpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _loopTask;

    public BenchmarkControlServer(
        int port,
        DispatcherQueue dispatcherQueue,
        Func<BenchmarkHealthSnapshot> getHealth,
        Func<Task> hideAsync,
        Func<Task<double>> showAndMeasureAsync,
        Func<int, Task<int>> seedTasksAsync,
        Func<int, Task<BenchmarkScrollMetrics>> scrollAndMeasureAsync,
        Func<string, int, Task<string[]>> startDownloadsAsync,
        Action requestExit)
    {
        _port = port;
        _dispatcherQueue = dispatcherQueue;
        _getHealth = getHealth;
        _hideAsync = hideAsync;
        _showAndMeasureAsync = showAndMeasureAsync;
        _seedTasksAsync = seedTasksAsync;
        _scrollAndMeasureAsync = scrollAndMeasureAsync;
        _startDownloadsAsync = startDownloadsAsync;
        _requestExit = requestExit;
    }

    public static bool TryGetConfiguredPort(out int port)
    {
        string? raw = Environment.GetEnvironmentVariable("OMNIDOWN_BENCHMARK_PORT");
        return int.TryParse(raw, out port) && port is >= 1024 and <= 65535;
    }

    public void Start()
    {
        _listener = new HttpListener();
        _listener.Prefixes.Add($"http://127.0.0.1:{_port}/bench/");
        _listener.Start();
        _cts = new CancellationTokenSource();
        CancellationToken token = _cts.Token;
        _loopTask = Task.Run(() => ListenLoopAsync(token), token);
    }

    private async Task ListenLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested && _listener is { IsListening: true })
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync().WaitAsync(token).ConfigureAwait(false);
            }
            catch
            {
                break;
            }

            _ = Task.Run(() => HandleRequestAsync(context), token);
        }
    }

    private async Task HandleRequestAsync(HttpListenerContext context)
    {
        try
        {
            string path = (context.Request.Url?.AbsolutePath ?? string.Empty).TrimEnd('/').ToLowerInvariant();
            object payload;

            switch (path)
            {
                case "/bench/health":
                    payload = await InvokeOnUiAsync(() => Task.FromResult(_getHealth())).ConfigureAwait(false);
                    break;

                case "/bench/hide":
                    await InvokeOnUiAsync(async () =>
                    {
                        await _hideAsync();
                        return true;
                    }).ConfigureAwait(false);
                    payload = new { ok = true };
                    break;

                case "/bench/show":
                    double restoreMs = await InvokeOnUiAsync(_showAndMeasureAsync).ConfigureAwait(false);
                    payload = new { ok = true, restoreMs };
                    break;

                case "/bench/seed":
                    int count = int.TryParse(context.Request.QueryString["count"], out int parsedCount) ? parsedCount : 100;
                    int seeded = await InvokeOnUiAsync(() => _seedTasksAsync(count)).ConfigureAwait(false);
                    payload = new { ok = true, seeded };
                    break;

                case "/bench/scroll":
                    int steps = int.TryParse(context.Request.QueryString["steps"], out int parsedSteps) ? parsedSteps : 40;
                    BenchmarkScrollMetrics metrics = await InvokeOnUiAsync(() => _scrollAndMeasureAsync(steps)).ConfigureAwait(false);
                    payload = metrics;
                    break;

                case "/bench/download":
                    string url = context.Request.QueryString["url"] ?? string.Empty;
                    int dlCount = int.TryParse(context.Request.QueryString["count"], out int parsedDl) ? parsedDl : 1;
                    string[] gids = await InvokeOnUiAsync(() => _startDownloadsAsync(url, dlCount)).ConfigureAwait(false);
                    payload = new { ok = true, gids };
                    break;

                case "/bench/exit":
                    await WriteJsonAsync(context.Response, 200, new { ok = true }).ConfigureAwait(false);
                    _dispatcherQueue.TryEnqueue(() => _requestExit());
                    return;

                default:
                    await WriteJsonAsync(context.Response, 404, new { error = "Not found" }).ConfigureAwait(false);
                    return;
            }

            await WriteJsonAsync(context.Response, 200, payload).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            try
            {
                await WriteJsonAsync(context.Response, 500, new { error = ex.Message }).ConfigureAwait(false);
            }
            catch
            {
            }
        }
    }

    private Task<T> InvokeOnUiAsync<T>(Func<Task<T>> action)
    {
        TaskCompletionSource<T> tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_dispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                T result = await action();
                tcs.TrySetResult(result);
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        }))
        {
            tcs.TrySetException(new InvalidOperationException("UI DispatcherQueue unavailable."));
        }

        return tcs.Task;
    }

    private static async Task WriteJsonAsync(HttpListenerResponse response, int statusCode, object payload)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, JsonOptions));
        response.StatusCode = statusCode;
        response.ContentType = "application/json; charset=utf-8";
        response.ContentLength64 = bytes.Length;
        await response.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
        response.OutputStream.Close();
    }

    public void Dispose()
    {
        try
        {
            _cts?.Cancel();
            _listener?.Stop();
            _listener?.Close();
        }
        catch
        {
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            _listener = null;
        }
    }
}
