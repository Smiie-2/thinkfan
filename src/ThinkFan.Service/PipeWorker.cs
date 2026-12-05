using System.IO.Pipes;
using System.Runtime.Versioning;
using ThinkFan.Ipc;

namespace ThinkFan.Service;

/// <summary>Serializes hardware work; deadlines apply independently of frames and client I/O.</summary>
public sealed class PipeWorker(FanSession session, ServiceOptions options, Action<string>? report = null)
{
    [SupportedOSPlatform("windows")]
    public async Task RunAsync(NamedPipeServerStream pipe, CancellationToken stop)
    {
        await using var server = new WindowsPipeIpcServer(pipe, ownsPipe: false);
        await RunAsync(server, stop).ConfigureAwait(false);
    }

    public async Task RunAsync(ILocalIpcServer server, CancellationToken stop)
    {
        var nextPoll = 0L;
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var stream = await AwaitWithWatchdog(server.AcceptClientAsync(stop), stop);
                session.Connect();
                try
                {
                    while (!stop.IsCancellationRequested)
                    {
                        using var read = CancellationTokenSource.CreateLinkedTokenSource(stop);
                        read.CancelAfter(options.FrameTimeout);
                        var message = await AwaitWithWatchdog(IpcPipe.ReadMessageAsync(stream, 16384, read.Token).AsTask(), stop);
                        if (message is null || stop.IsCancellationRequested) break;
                        var response = session.Handle(message);
                        using var write = CancellationTokenSource.CreateLinkedTokenSource(stop);
                        write.CancelAfter(options.ReplyTimeout);
                        await AwaitWithWatchdog(IpcPipe.WriteMessageAsync(stream, response, write.Token).AsTask().AsResult(), stop);
                    }
                }
                catch (Exception ex) when (ex is IOException or OperationCanceledException or IpcProtocolException)
                {
                    if (!stop.IsCancellationRequested && ex is not IOException) report?.Invoke($"IPC session ended: {ex.Message}");
                }
                finally
                {
                    session.Disconnect();
                    server.DisconnectClient(stream);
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
