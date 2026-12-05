using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.Principal;

namespace ThinkFan.Ipc;

/// <summary>One serialized GUI connection. Commands are never replayed after a lost reply.</summary>
public sealed class FanServiceClient : IDisposable
{
    private readonly Func<ILocalIpcClient> _newClient;
    private ILocalIpcClient? _client;
    private Stream? _stream;
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(5);
    public bool Connected => _stream is not null;

    public FanServiceClient() : this(LocalIpcDefaults.CreateDefaultClient) { }

    /// <summary>
    /// Client for the verification harness: an explicitly named pipe (Windows) or private Unix
    /// socket (Linux) whose owner matches the current user.
    /// </summary>
    public static FanServiceClient ForFixture(string endpointName) =>
        new(() => LocalIpcDefaults.CreateFixtureClient(endpointName));

    [SupportedOSPlatform("windows")]
    public static FanServiceClient ForFixture(string pipeName, SecurityIdentifier expectedOwner) =>
        new(() => new WindowsPipeIpcClient(
            () => LocalServicePipe.CreateClientFor(pipeName),
            pipe => LocalServicePipe.OwnerOf(pipe)?.Value == expectedOwner.Value));

    public FanServiceClient(Func<ILocalIpcClient> newClient) => _newClient = newClient;

    [SupportedOSPlatform("windows")]
    internal FanServiceClient(Func<NamedPipeClientStream> newPipe, Func<NamedPipeClientStream, bool> verify)
        : this(() => new WindowsPipeIpcClient(newPipe, verify)) { }

    public async Task<StatusMessage> ConnectAsync(CancellationToken cancel = default)
    {
        Dispose();
        _client = _newClient();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(Deadline);
            _stream = await _client.ConnectAsync(timeout.Token).ConfigureAwait(false);
            return await StatusAsync(cancel).ConfigureAwait(false);
        }
        catch { Dispose(); throw; }
    }

    public async Task<StatusMessage> StatusAsync(CancellationToken cancel = default)
        => await RequestAsync(new HelloMessage("ThinkFan Desktop"), cancel).ConfigureAwait(false) as StatusMessage
           ?? throw new IpcProtocolException("Unexpected service status response.");

    public async Task HeartbeatAsync(CancellationToken cancel = default)
    {
        if (await RequestAsync(new HeartbeatMessage(Environment.TickCount64), cancel).ConfigureAwait(false) is not AckMessage)
            throw new IpcProtocolException("Heartbeat was not acknowledged.");
    }

    public async Task<ErrorMessage?> CommandAsync(IpcMessage request, CancellationToken cancel = default)
        => await RequestAsync(request, cancel).ConfigureAwait(false) switch
        {
            AckMessage => null, ErrorMessage error => error,
            _ => throw new IpcProtocolException("Unexpected command response."),
        };

    private async Task<IpcMessage> RequestAsync(IpcMessage request, CancellationToken cancel)
    {
        var stream = _stream ?? throw new InvalidOperationException("The service is disconnected.");
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(Deadline);
            await IpcPipe.WriteMessageAsync(stream, request, timeout.Token).ConfigureAwait(false);
            return await IpcPipe.ReadMessageAsync(stream, 16384, timeout.Token).ConfigureAwait(false)
                ?? throw new EndOfStreamException();
        }
        catch { Dispose(); throw; }
    }

    public void Dispose()
    {
        _stream = null;
        _client?.Dispose();
        _client = null;
    }
}
