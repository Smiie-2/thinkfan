namespace ThinkFan.Ipc;

/// <summary>
/// Platform-neutral local IPC server endpoint (SDDL-protected named pipe on Windows;
/// flock-guarded, SO_PEERCRED-verified Unix domain socket on Linux).
/// </summary>
public interface ILocalIpcServer : IAsyncDisposable
{
    /// <summary>Waits for and authenticates the next authorized client connection.</summary>
    Task<Stream> AcceptClientAsync(CancellationToken cancellationToken);

    /// <summary>Ends the active client session while keeping the server endpoint alive.</summary>
    void DisconnectClient(Stream clientStream);
}

/// <summary>
/// Platform-neutral local IPC client connection that verifies the server's identity
/// (<c>LocalSystem</c> SID on Windows; <c>uid == 0</c> or fixture UID via <c>SO_PEERCRED</c> on Linux).
/// </summary>
public interface ILocalIpcClient : IDisposable
{
    /// <summary>True when a verified stream is open.</summary>
    bool IsConnected { get; }

    /// <summary>Connects to the server, verifies its peer identity, and returns the bidirectional stream.</summary>
    Task<Stream> ConnectAsync(CancellationToken cancellationToken);
}
