using System.IO.Pipes;
using ThinkFan.Ipc;

namespace ThinkFan.Service;

/// <summary>Serializes hardware work; deadlines apply independently of frames and client I/O.</summary>
public sealed class PipeWorker(FanSession session, ServiceOptions options, Action<string>? report = null)
{
    public async Task RunAsync(NamedPipeServerStream pipe, CancellationToken stop)
    {
        var nextPoll = 0L;
        try
        {
            while (!stop.IsCancellationRequested)
            {
                await AwaitWithWatchdog(pipe.WaitForConnectionAsync(stop).AsResult(), stop);
                session.Connect();
                try
                {
                    while (!stop.IsCancellationRequested)
                    {
                        using var read = CancellationTokenSource.CreateLinkedTokenSource(stop);
                        read.CancelAfter(options.FrameTimeout);
                        var message = await AwaitWithWatchdog(IpcPipe.ReadMessageAsync(pipe, 16384, read.Token).AsTask(), stop);
                        if (message is null || stop.IsCancellationRequested) break;
                        var response = session.Handle(message);
                        using var write = CancellationTokenSource.CreateLinkedTokenSource(stop);
                        write.CancelAfter(options.ReplyTimeout);
                        await AwaitWithWatchdog(IpcPipe.WriteMessageAsync(pipe, response, write.Token).AsTask().AsResult(), stop);
                    }
                }
                catch (Exception ex) when (ex is IOException or OperationCanceledException or IpcProtocolException)
                {
                    if (!stop.IsCancellationRequested && ex is not IOException) report?.Invoke($"IPC session ended: {ex.Message}");
                }
                finally
                {
                    session.Disconnect();
                    // Keep the first-instance pipe handle alive, even between clients.
                    try { pipe.Disconnect(); }
                    catch (InvalidOperationException) { }
                }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        finally { session.Shutdown(); }

        async Task<T> AwaitWithWatchdog<T>(Task<T> operation, CancellationToken cancellation)
        {
            // Do not return or reuse the stream until pending overlapped I/O completes/cancels.
            while (!cancellation.IsCancellationRequested)
            {
                if (Environment.TickCount64 >= nextPoll)
                {
                    session.Maintain();
                    nextPoll = Environment.TickCount64 + (long)options.PollInterval.TotalMilliseconds;
                }
                if (operation.IsCompleted) break;
                using var delay = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                await Task.WhenAny(operation, Task.Delay(TimeSpan.FromMilliseconds(Math.Max(1, nextPoll - Environment.TickCount64)), delay.Token));
                await delay.CancelAsync();
            }
            return await operation;
        }
    }
}

internal static class PipeTasks
{
    internal static async Task<bool> AsResult(this Task task)
    {
        await task;
        return true;
    }
}
