using System.Runtime.Versioning;
using System.Security.Principal;
using ThinkFan.Core.Ec;
using ThinkFan.Core.Simulation;
using ThinkFan.Ipc;
using ThinkFan.Service;

namespace ThinkFan.Fixture;

/// <summary>
/// Verification harness for the desktop app. Hosts the real <see cref="PipeWorker"/> and
/// <see cref="FanSession"/> over a simulated Type2 EC on a private, caller-named pipe (Windows)
/// or private Unix domain socket (Linux) owned by the current user.
/// </summary>
internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        if (args.Length < 2 || args[0] is not ("--pipe" or "--socket"))
        {
            Console.Error.WriteLine("usage: ThinkFan.Fixture --pipe NAME [--idle 54]");
            return 1;
        }

        var name = args[1];
        if (name.Length is < 5 or > 64 || !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
        {
            Console.Error.WriteLine("invalid endpoint name");
            return 1;
        }

        var idle = 54d;
        var idleIndex = Array.IndexOf(args, "--idle");
        if (idleIndex >= 0 && idleIndex + 1 < args.Length && double.TryParse(args[idleIndex + 1], out var parsed))
        {
            idle = parsed;
        }

        using var timeout = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; timeout.Cancel(); };

        await using var server = CreateServer(name);

        var ecu = new SimulatedEc(new SimulatedEcOptions { DttOverrideInterval = null, IdleTemperatureC = idle });
        using var ports = ecu.CreatePortIo(EcPortLayout.Type2Classic);

        using var plantTimer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
        var plant = Task.Run(async () =>
        {
            try
            {
                while (await plantTimer.WaitForNextTickAsync())
                {
                    ecu.Advance(TimeSpan.FromMilliseconds(100));
                }
            }
            catch (OperationCanceledException) { }
        });

        var ec = new AcpiEcTransport(ports, new EcTransportOptions
        {
            Layouts = [EcPortLayout.Type2Classic],
            RequireOutputBufferFull = true,
            UseEcMutex = false,
            Sleep = _ => { },
        });
        ec.Open();
        using var fan = ReleaseEcTransport.CreateFan(ec, writes: true);
        var options = new ServiceOptions(true)
        {
            HeartbeatTimeout = TimeSpan.FromSeconds(5),
            PollInterval = TimeSpan.FromMilliseconds(200),
            FrameTimeout = TimeSpan.FromSeconds(5),
        };
        void Report(string notice) => Console.WriteLine($"event: {notice}");

        var worker = new PipeWorker(new FanSession(fan, options, () => null, Report), options, Report);
        Console.WriteLine($"READY {name} pid={Environment.ProcessId}");
        Console.Out.Flush();
        try { await worker.RunAsync(server, timeout.Token); }
        catch (OperationCanceledException) { }
        plantTimer.Dispose();
        try { await plant; } catch { }
        return 0;
    }

    private static ILocalIpcServer CreateServer(string name)
    {
        if (OperatingSystem.IsWindows())
        {
            return CreateWindowsServer(name);
        }

        if (OperatingSystem.IsLinux())
        {
            return CreateLinuxServer(name);
        }

        throw new PlatformNotSupportedException("ThinkFan.Fixture supports Windows and Linux only.");
    }

    [SupportedOSPlatform("windows")]
    private static ILocalIpcServer CreateWindowsServer(string name)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var sid = identity.User!.Value;
        var sddl = $"O:{sid}D:P(D;;GA;;;NU)(D;;GA;;;AN)(A;;0x0012019b;;;{sid})";
        var pipe = LocalServicePipe.CreateNative(name, sddl);
        return new WindowsPipeIpcServer(pipe);
    }

    [SupportedOSPlatform("linux")]
    private static ILocalIpcServer CreateLinuxServer(string name)
    {
        var uid = UnixPeerCredentials.GetCurrentUid();
        var path = UnixSocketIpcTransport.FixtureSocketPath(name);
        return UnixSocketIpcServer.Create(
            path,
            allowedUids: [uid],
            socketMode: UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }
}
