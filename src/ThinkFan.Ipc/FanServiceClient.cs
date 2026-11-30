using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.Principal;

namespace ThinkFan.Ipc;

/// <summary>One serialized GUI connection. Commands are never replayed after a lost reply.</summary>
public sealed class FanServiceClient : IDisposable
{
    private readonly Func<NamedPipeClientStream> _newPipe;
    private readonly Func<NamedPipeClientStream, bool> _verify;
    private NamedPipeClientStream? _pipe;
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(2);
    public bool Connected => _pipe is not null;

    [SupportedOSPlatform("windows")]
    public FanServiceClient() : this(LocalServicePipe.CreateClient, LocalServicePipe.IsSystemOwned) { }

    /// <summary>
    /// Client for the packaged-app verification harness: an explicitly named pipe whose owner must
    /// equal <paramref name="expectedOwner"/>. The release app only reaches this through its
    /// guarded <c>--fixture-pipe</c> switch.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static FanServiceClient ForFixture(string pipeName, SecurityIdentifier expectedOwner) =>
        new(() => LocalServicePipe.CreateClientFor(pipeName),
            pipe => LocalServicePipe.OwnerOf(pipe)?.Value == expectedOwner.Value);

    internal FanServiceClient(Func<NamedPipeClientStream> newPipe, Func<NamedPipeClientStream, bool> verify)
    { _newPipe = newPipe; _verify = verify; }

    public async Task<StatusMessage> ConnectAsync(CancellationToken cancel = default)
    {
        Dispose();
        _pipe = _newPipe();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(Deadline);
            await _pipe.ConnectAsync(timeout.Token);
            if (!_verify(_pipe)) throw new UnauthorizedAccessException("The local pipe is not owned by the ThinkFan SYSTEM service.");
            return await StatusAsync(cancel);
        }
        catch { Dispose(); throw; }
    }

    public async Task<StatusMessage> StatusAsync(CancellationToken cancel = default)
        => await RequestAsync(new HelloMessage("ThinkFan Desktop"), cancel) as StatusMessage
           ?? throw new IpcProtocolException("Unexpected service status response.");

    public async Task HeartbeatAsync(CancellationToken cancel = default)
    {
        if (await RequestAsync(new HeartbeatMessage(Environment.TickCount64), cancel) is not AckMessage)
            throw new IpcProtocolException("Heartbeat was not acknowledged.");
    }

    public async Task<ErrorMessage?> CommandAsync(IpcMessage request, CancellationToken cancel = default)
        => await RequestAsync(request, cancel) switch
        {
            AckMessage => null, ErrorMessage error => error,
            _ => throw new IpcProtocolException("Unexpected command response."),
        };

    private async Task<IpcMessage> RequestAsync(IpcMessage request, CancellationToken cancel)
    {
        var pipe = _pipe ?? throw new InvalidOperationException("The service is disconnected.");
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(Deadline);
            await IpcPipe.WriteMessageAsync(pipe, request, timeout.Token);
            return await IpcPipe.ReadMessageAsync(pipe, 16384, timeout.Token) ?? throw new EndOfStreamException();
        }
        catch { Dispose(); throw; }
    }

    public void Dispose()
    {
        _pipe?.Dispose();
        _pipe = null;
    }
}
