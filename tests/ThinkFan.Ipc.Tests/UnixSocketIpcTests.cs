using System.Runtime.Versioning;
using ThinkFan.Ipc;
using Xunit;

namespace ThinkFan.Ipc.Tests;

public sealed class UnixSocketIpcTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"thinkfan-uds-{Guid.NewGuid():N}");

    public UnixSocketIpcTests()
    {
        Directory.CreateDirectory(_dir);
    }

    [Fact]
    public async Task Unix_socket_server_and_client_round_trip_and_enforce_lock_and_peercred()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        await RunLinuxRoundTripAsync();
    }

    [SupportedOSPlatform("linux")]
    private async Task RunLinuxRoundTripAsync()
    {
        var uid = UnixPeerCredentials.GetCurrentUid();
        var sockPath = Path.Combine(_dir, "test.sock");
        var lockPath = Path.Combine(_dir, "test.lock");

        await using var server = UnixSocketIpcServer.Create(
            sockPath,
            allowedUids: [uid],
            socketMode: UnixFileMode.UserRead | UnixFileMode.UserWrite,
            lockPath: lockPath);

        // Single-instance lock prevents a second server on the same path.
        Assert.Throws<IOException>(() => UnixSocketIpcServer.Create(
            sockPath,
            allowedUids: [uid],
            socketMode: UnixFileMode.UserRead | UnixFileMode.UserWrite,
            lockPath: lockPath));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var wrongUidClient = new UnixSocketIpcClient(sockPath, expectedServerUid: uid + 1);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => wrongUidClient.ConnectAsync(cts.Token));

        var serverTask = Task.Run(async () =>
        {
            // Drain any earlier aborted connection (e.g. from wrongUidClient) and handle the valid client.
            while (!cts.IsCancellationRequested)
            {
                var stream = await server.AcceptClientAsync(cts.Token);
                try
                {
                    var msg = await IpcPipe.ReadMessageAsync(stream, cancellationToken: cts.Token);
                    if (msg is null) continue;
                    Assert.IsType<HelloMessage>(msg);
                    await IpcPipe.WriteMessageAsync(stream, new StatusMessage("bios", 128, 2500, [42.0], "bios"), cts.Token);
                    break;
                }
                finally
                {
                    server.DisconnectClient(stream);
                }
            }
        }, cts.Token);

        using var client = new FanServiceClient(() => new UnixSocketIpcClient(sockPath, expectedServerUid: uid));
        var status = await client.ConnectAsync(cts.Token);
        Assert.Equal(("bios", "bios", 128), (status.Mode, status.FanController, status.FanLevel));

        await serverTask;
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_dir))
                Directory.Delete(_dir, recursive: true);
        }
        catch
        {
            // best-effort temp cleanup
        }
    }
}
