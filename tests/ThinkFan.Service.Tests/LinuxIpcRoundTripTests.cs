using System.Collections.Concurrent;
using System.Runtime.Versioning;
using ThinkFan.Core.Hardware;
using ThinkFan.Ipc;
using ThinkFan.Service;
using Xunit;

namespace ThinkFan.Service.Tests;

public sealed class LinuxIpcRoundTripTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"thinkfan-linsvc-{Guid.NewGuid():N}");

    public LinuxIpcRoundTripTests()
    {
        Directory.CreateDirectory(_root);
    }

    [Fact]
    public async Task Linux_unix_socket_and_thinkpad_acpi_round_trip()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        await RunLinuxIntegrationAsync();
    }

    [SupportedOSPlatform("linux")]
    private async Task RunLinuxIntegrationAsync()
    {
        var fanProc = Path.Combine(_root, "fan");
        var hwmonBase = Path.Combine(_root, "hwmon");
        var hwmonDir = Path.Combine(hwmonBase, "hwmon2");
        Directory.CreateDirectory(hwmonDir);
        File.WriteAllText(Path.Combine(hwmonDir, "name"), "thinkpad\n");
        File.WriteAllText(Path.Combine(hwmonDir, "temp1_input"), "54000\n");

        void WriteProc(string level, int rpm) =>
            File.WriteAllText(fanProc, $"status:\t\tenabled\nspeed:\t\t{rpm}\nlevel:\t\t{level}\n");

        WriteProc("auto", 2500);
        var lastWatchdog = -1;

        using var fan = new ThinkPadAcpiFan(new ThinkPadAcpiOptions
        {
            FanProcPath = fanProc,
            HwmonBasePath = hwmonBase,
            EnableWrites = true,
            AllowFullSpeedLevel = true,
            KernelWatchdogSeconds = 15,
            WriteProcCommand = (_, cmd) =>
            {
                if (cmd.StartsWith("level ", StringComparison.Ordinal))
                {
                    var lvl = cmd["level ".Length..];
                    var rpm = lvl == "0" ? 0 : lvl == "disengaged" ? 5000 : 3000;
                    WriteProc(lvl, rpm);
                }
                else if (cmd.StartsWith("watchdog ", StringComparison.Ordinal))
                {
                    lastWatchdog = int.Parse(cmd["watchdog ".Length..]);
                }
            },
        });

        var uid = UnixPeerCredentials.GetCurrentUid();
        var sockPath = Path.Combine(_root, "thinkfan.sock");
        await using var server = UnixSocketIpcServer.Create(
            sockPath,
            allowedUids: [uid],
            socketMode: UnixFileMode.UserRead | UnixFileMode.UserWrite);

        var opts = new ServiceOptions(EnableWrites: true)
        {
            HeartbeatTimeout = TimeSpan.FromMilliseconds(800),
            PollInterval = TimeSpan.FromMilliseconds(30),
            FrameTimeout = TimeSpan.FromMilliseconds(1600),
            KernelWatchdogTimeout = TimeSpan.FromSeconds(15),
        };

        var events = new ConcurrentQueue<string>();
        var worker = new PipeWorker(new FanSession(fan, opts, () => null, events.Enqueue), opts, events.Enqueue);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        var run = worker.RunAsync(server, stop.Token);

        using var client = new FanServiceClient(() => new UnixSocketIpcClient(sockPath, uid));
        try
        {
            var initial = await client.ConnectAsync(timeout.Token);
            Assert.Equal(("bios", "bios", 128), (initial.Mode, initial.FanController, initial.FanLevel));

            await client.HeartbeatAsync(timeout.Token);
            Assert.Null(await client.CommandAsync(new SetProfileMessage("performance"), timeout.Token));
            Assert.Null(await client.CommandAsync(new SetModeMessage(FanMode.Smart), timeout.Token));
            var smart = await client.StatusAsync(timeout.Token);
            Assert.Equal(("smart", "performance", 5, 54), (smart.Mode, smart.Profile, smart.FanLevel, smart.CpuC));
            Assert.Equal(15, lastWatchdog);

            Assert.Null(await client.CommandAsync(new SetLevelMessage(2), timeout.Token));
            var manual = await client.StatusAsync(timeout.Token);
            Assert.Equal(("manual", 2), (manual.Mode, manual.FanLevel));

            await client.CommandAsync(new SetModeMessage(FanMode.Bios), timeout.Token);
            var bios = await client.StatusAsync(timeout.Token);
            Assert.Equal(("bios", "bios", 128), (bios.Mode, bios.FanController, bios.FanLevel));
            Assert.Equal(0, lastWatchdog);

            // Disconnect while holding Manual level 5 triggers clean BIOS hand-back + watchdog disarm.
            await client.CommandAsync(new SetLevelMessage(5), timeout.Token);
            client.Dispose();
            while (!fan.ReadControl().IsBiosAuto)
            {
                await Task.Delay(20, timeout.Token);
            }

            Assert.Equal(0, lastWatchdog);
            Assert.Contains("Client disconnected", events);

            await stop.CancelAsync();
            await run.WaitAsync(timeout.Token);
        }
        finally
        {
            client.Dispose();
            await stop.CancelAsync();
            try { await run.WaitAsync(TimeSpan.FromSeconds(3)); } catch { }
        }
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch
        {
            // best-effort temp cleanup
        }
    }
}
