using Microsoft.UI.Dispatching;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace OmniDown.Services.Host;

/// <summary>
/// Single adaptive polling pump that drives aria2 state refreshes independently
/// of whether MainWindow is created, visible, or hidden in the system tray.
/// </summary>
internal sealed class BackgroundDownloadPump : IDisposable
{
    private readonly DispatcherQueue _dispatcherQueue;
    private readonly Func<Task> _tickAsync;
    private readonly Func<TimeSpan> _getInterval;
    private readonly SemaphoreSlim _wakeSignal = new(0, 1);
    private CancellationTokenSource? _cts;
    private Task? _loopTask;
    private bool _isDisposed;

    public bool IsRunning => _cts is not null && !_cts.IsCancellationRequested;

    public BackgroundDownloadPump(
        DispatcherQueue dispatcherQueue,
        Func<Task> tickAsync,
        Func<TimeSpan> getInterval)
    {
        _dispatcherQueue = dispatcherQueue;
        _tickAsync = tickAsync;
        _getInterval = getInterval;
    }

    public void Start()
    {
        if (_isDisposed || IsRunning)
        {
            return;
        }

        _cts = new CancellationTokenSource();
        CancellationToken token = _cts.Token;
        _loopTask = Task.Run(() => RunLoopAsync(token), token);
    }

    public void Stop()
    {
        CancellationTokenSource? cts = _cts;
        _cts = null;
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

    public void Wake()
    {
        if (_isDisposed || !IsRunning)
        {
            return;
        }

        try
        {
            if (_wakeSignal.CurrentCount == 0)
            {
                _wakeSignal.Release();
            }
        }
        catch (ObjectDisposedException)
        {
        }
        catch (SemaphoreFullException)
        {
        }
    }

    private async Task RunLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            TimeSpan delay = _getInterval();
            if (delay < TimeSpan.FromMilliseconds(250))
            {
                delay = TimeSpan.FromMilliseconds(250);
            }

            try
            {
                await _wakeSignal.WaitAsync(delay, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }

            if (token.IsCancellationRequested)
            {
                break;
            }

            await InvokeTickOnUiThreadAsync(token).ConfigureAwait(false);
        }
    }

    private Task InvokeTickOnUiThreadAsync(CancellationToken token)
    {
        TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        bool enqueued = _dispatcherQueue.TryEnqueue(async () =>
        {
            if (token.IsCancellationRequested)
            {
                completion.TrySetResult();
                return;
            }

            try
            {
                await _tickAsync();
            }
            catch
            {
                // Tick handler logs its own errors; keep the pump alive.
            }
            finally
            {
                completion.TrySetResult();
            }
        });

        if (!enqueued)
        {
            completion.TrySetResult();
        }

        return completion.Task;
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        Stop();
        _wakeSignal.Dispose();
    }
}
