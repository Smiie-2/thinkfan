using System.Runtime.Versioning;
using System.Security.Principal;
using ThinkFan.Core.Ec;
using ThinkFan.Core.Simulation;
using ThinkFan.Service;

namespace ThinkFan.Fixture;

/// <summary>
/// Verification harness for the packaged desktop app. Hosts the real <see cref="PipeWorker"/> and
/// <see cref="FanSession"/> over a simulated Type2 EC on a private, caller-named pipe owned by the
/// current user. It can never reach hardware: no PawnIO, no service registration, no ACL for
/// SYSTEM. The packaged UI is pointed at it with <c>--fixture-pipe NAME</c>.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        if (!OperatingSystem.IsWindows()) return 2;
        if (args.Length < 2 || args[0] != "--pipe")
        {
            Console.Error.WriteLine("usage: ThinkFan.Fixture --pipe NAME [--idle 54]");
            return 1;
        }

        var name = args[1];
        if (name.Length is < 5 or > 64 || !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
        {
            Console.Error.WriteLine("invalid pipe name");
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

        using var identity = WindowsIdentity.GetCurrent();
        var sid = identity.User!.Value;
        var sddl = $"O:{sid}D:P(D;;GA;;;NU)(D;;GA;;;AN)(A;;0x0012019b;;;{sid})";
        await using var pipe = ThinkFan.Ipc.LocalServicePipe.CreateNative(name, sddl);

        var ecu = new SimulatedEc(new SimulatedEcOptions { DttOverrideInterval = null, IdleTemperatureC = idle });
        using var ports = ecu.CreatePortIo(EcPortLayout.Type2Classic);

        // In production the EC advances on its own; here a timer plays that role so the fan spins
        // up (and RPM is real) instead of the service seeing a stuck 0 RPM and giving up.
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
        try { await worker.RunAsync(pipe, timeout.Token); }
        catch (OperationCanceledException) { }
        plantTimer.Dispose();
        try { await plant; } catch { }
        return 0;
    }
}
