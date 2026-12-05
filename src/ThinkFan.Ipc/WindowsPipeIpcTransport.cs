using System.IO.Pipes;
using System.Runtime.Versioning;

namespace ThinkFan.Ipc;

[SupportedOSPlatform("windows")]
public sealed class WindowsPipeIpcServer(NamedPipeServerStream pipe, bool ownsPipe = true) : ILocalIpcServer
{
    public async Task<Stream> AcceptClientAsync(CancellationToken cancellationToken)
    {
        await pipe.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
        return pipe;
    }

    public void DisconnectClient(Stream clientStream)
    {
        // Keep the first-instance pipe handle alive between client sessions.
        try { pipe.Disconnect(); }
        catch (InvalidOperationException) { }
    }

    public async ValueTask DisposeAsync()
    {
        if (ownsPipe)
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
        }
    }
}

[SupportedOSPlatform("windows")]
public sealed class WindowsPipeIpcClient(
    Func<NamedPipeClientStream> factory,
    Func<NamedPipeClientStream, bool> verify) : ILocalIpcClient
{
    private NamedPipeClientStream? _pipe;

    public bool IsConnected => _pipe is not null;

    public async Task<Stream> ConnectAsync(CancellationToken cancellationToken)
    {
        Dispose();
        var pipe = factory();
        _pipe = pipe;
        try
        {
            await pipe.ConnectAsync(cancellationToken).ConfigureAwait(false);
            if (!verify(pipe))
            {
                throw new UnauthorizedAccessException("The local pipe is not owned by the ThinkFan SYSTEM service.");
            }

            return pipe;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        _pipe?.Dispose();
        _pipe = null;
    }
}
