using System.ComponentModel;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace ThinkFan.Ipc;

[SupportedOSPlatform("linux")]
public readonly record struct UnixPeerCredentials(int Pid, uint Uid, uint Gid)
{
    private const int SolSocket = 1;
    private const int SoPeerCred = 17;

    public static UnixPeerCredentials Read(Socket socket)
    {
        Span<byte> raw = stackalloc byte[12];
        var len = socket.GetRawSocketOption(SolSocket, SoPeerCred, raw);
        if (len < 12)
        {
            throw new IOException("SO_PEERCRED returned an incomplete credential struct.");
        }

        var pid = MemoryMarshal.Read<int>(raw[..4]);
        var uid = MemoryMarshal.Read<uint>(raw.Slice(4, 4));
        var gid = MemoryMarshal.Read<uint>(raw.Slice(8, 4));
        return new UnixPeerCredentials(pid, uid, gid);
    }

    public static uint GetCurrentUid() => geteuid();

    public static uint GetCurrentGid() => getegid();

    public static void SetOwner(string path, uint uid, uint gid)
    {
        if (chown(path, uid, gid) != 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), $"chown({path}, {uid}, {gid}) failed.");
        }
    }

    [DllImport("libc", ExactSpelling = true)]
    private static extern uint geteuid();

    [DllImport("libc", ExactSpelling = true)]
    private static extern uint getegid();

    [DllImport("libc", ExactSpelling = true, SetLastError = true)]
    private static extern int chown(string path, uint owner, uint group);
}

[SupportedOSPlatform("linux")]
public static class UnixSocketIpcTransport
{
    public const string DefaultRuntimeDirectory = "/run/thinkfan";
    public const string DefaultSocketPath = "/run/thinkfan/thinkfan.sock";
    public const string DefaultLockPath = "/run/thinkfan/thinkfan.lock";

    public static string FixtureSocketPath(string name)
    {
        var runtimeDir = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        var baseDir = !string.IsNullOrWhiteSpace(runtimeDir) && Directory.Exists(runtimeDir)
            ? runtimeDir
            : Path.GetTempPath();
        var uid = UnixPeerCredentials.GetCurrentUid();
        return Path.Combine(baseDir, $"thinkfan-fixture-{uid}-{name}.sock");
    }
}

[SupportedOSPlatform("linux")]
public sealed class UnixSocketIpcServer : ILocalIpcServer
{
    private readonly string _socketPath;
    private readonly FileStream _lockStream;
    private readonly Socket _listener;
    private readonly HashSet<uint> _allowedUids;
    private bool _disposed;

    private UnixSocketIpcServer(string socketPath, FileStream lockStream, Socket listener, IEnumerable<uint> allowedUids)
    {
        _socketPath = socketPath;
        _lockStream = lockStream;
        _listener = listener;
        _allowedUids = [.. allowedUids];
    }

    public static UnixSocketIpcServer Create(
        string socketPath,
        IEnumerable<uint> allowedUids,
        UnixFileMode socketMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.GroupWrite,
        uint? groupId = null,
        string? lockPath = null)
    {
        var fullSocketPath = Path.GetFullPath(socketPath);
        var parentDir = Path.GetDirectoryName(fullSocketPath)
            ?? throw new ArgumentException("Socket path must include a directory.", nameof(socketPath));

        RejectSymlinkHierarchy(parentDir);
        Directory.CreateDirectory(parentDir);

        if (File.Exists(fullSocketPath) && new FileInfo(fullSocketPath).LinkTarget is not null)
        {
            throw new IOException($"Refusing symlink socket path: {fullSocketPath}");
        }

        var effectiveLockPath = lockPath ?? fullSocketPath + ".lock";
        if (File.Exists(effectiveLockPath) && new FileInfo(effectiveLockPath).LinkTarget is not null)
        {
            throw new IOException($"Refusing symlink lock path: {effectiveLockPath}");
        }

        // Exclusive lock held for the lifetime of the server, matching FILE_FLAG_FIRST_PIPE_INSTANCE.
        var lockStream = new FileStream(effectiveLockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        Socket? listener = null;

        try
        {
            if (File.Exists(fullSocketPath))
            {
                File.Delete(fullSocketPath);
            }

            listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            listener.Bind(new UnixDomainSocketEndPoint(fullSocketPath));
            listener.Listen(1);

            if (groupId.HasValue)
            {
                UnixPeerCredentials.SetOwner(fullSocketPath, UnixPeerCredentials.GetCurrentUid(), groupId.Value);
            }

            File.SetUnixFileMode(fullSocketPath, socketMode);
            return new UnixSocketIpcServer(fullSocketPath, lockStream, listener, allowedUids);
        }
        catch
        {
            listener?.Dispose();
            lockStream.Dispose();
            throw;
        }
    }

    public async Task<Stream> AcceptClientAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        while (!cancellationToken.IsCancellationRequested)
        {
            var client = await _listener.AcceptAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var creds = UnixPeerCredentials.Read(client);
                if (!_allowedUids.Contains(creds.Uid))
                {
                    client.Dispose();
                    continue;
                }

                return new NetworkStream(client, ownsSocket: true);
            }
            catch
            {
                client.Dispose();
            }
        }

        throw new OperationCanceledException(cancellationToken);
    }

    public void DisconnectClient(Stream clientStream)
    {
        clientStream.Dispose();
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed) return ValueTask.CompletedTask;
        _disposed = true;

        try { _listener.Dispose(); } catch { }
        try { if (File.Exists(_socketPath)) File.Delete(_socketPath); } catch { }
        _lockStream.Dispose();
        return ValueTask.CompletedTask;
    }

    private static void RejectSymlinkHierarchy(string directoryPath)
    {
        for (var dir = new DirectoryInfo(directoryPath); dir is not null; dir = dir.Parent)
        {
            if (dir.Exists && dir.LinkTarget is not null)
            {
                throw new IOException($"Refusing symlink directory in IPC path: {dir.FullName}");
            }
        }
    }
}

[SupportedOSPlatform("linux")]
public sealed class UnixSocketIpcClient(string socketPath, uint expectedServerUid) : ILocalIpcClient
{
    private Socket? _socket;

    public bool IsConnected => _socket is { Connected: true };

    public async Task<Stream> ConnectAsync(CancellationToken cancellationToken)
    {
        Dispose();
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        _socket = socket;

        try
        {
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), cancellationToken).ConfigureAwait(false);
            var creds = UnixPeerCredentials.Read(socket);
            if (creds.Uid != expectedServerUid)
            {
                throw new UnauthorizedAccessException(
                    $"The local socket peer UID ({creds.Uid}) does not match expected service UID ({expectedServerUid}).");
            }

            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        _socket?.Dispose();
        _socket = null;
    }
}
