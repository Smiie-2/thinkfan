using System.Collections.Concurrent;
using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.Principal;
using ThinkFan.Core.Ec;
using ThinkFan.Core.Simulation;
using ThinkFan.Ipc;
using ThinkFan.Service;
using Xunit;

namespace ThinkFan.Service.Tests;

[SupportedOSPlatform("windows")]
public sealed class IpcRoundTripTests
{
    [Fact]
    public async Task Live_client_and_native_pipe_round_trip_with_simulated_Type2_EC()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("This integration test requires Windows.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        using var identity = WindowsIdentity.GetCurrent();
        var sid = identity.User!.Value;
        var name = $"thinkfan-test-{Guid.NewGuid():N}";
        var sddl = $"O:{sid}D:P(D;;GA;;;NU)(D;;GA;;;AN)(A;;0x0012019b;;;{sid})";
        await using var server = LocalServicePipe.CreateNative(name, sddl);
        Assert.Throws<Win32Exception>(() => LocalServicePipe.CreateNative(name, sddl));
        NamedPipeClientStream NewClient() => new(".", name, (PipeAccessRights)0x0012019b,
            PipeOptions.Asynchronous, TokenImpersonationLevel.Anonymous, HandleInheritability.None);
        using var impostorCheck = new FanServiceClient(NewClient, LocalServicePipe.IsSystemOwned);
        using var client = new FanServiceClient(NewClient, pipe => LocalServicePipe.GetOwner(pipe)?.Value == sid);
        var ecu = new SimulatedEc(new SimulatedEcOptions { DttOverrideInterval = null, IdleTemperatureC = 54 });
        using var ports = ecu.CreatePortIo(EcPortLayout.Type2Classic);
        var ec = new AcpiEcTransport(ports, new EcTransportOptions { Layouts = [EcPortLayout.Type2Classic],
            RequireOutputBufferFull = true, UseEcMutex = false, Sleep = _ => { } });
        ec.Open();
        using var fan = ReleaseEcTransport.CreateFan(ec, true);
        var opts = new ServiceOptions(true) { HeartbeatTimeout = TimeSpan.FromMilliseconds(800),
            PollInterval = TimeSpan.FromMilliseconds(30), FrameTimeout = TimeSpan.FromMilliseconds(1600) };
        var events = new ConcurrentQueue<string>();
        var worker = new PipeWorker(new FanSession(fan, opts, () => null, events.Enqueue), opts, events.Enqueue);
        var run = worker.RunAsync(server, stop.Token);
        try
        {
            if (!identity.IsSystem)
                await Assert.ThrowsAsync<UnauthorizedAccessException>(() => impostorCheck.ConnectAsync(timeout.Token));
            AssertBios(await client.ConnectAsync(timeout.Token));
            await client.HeartbeatAsync(timeout.Token);
            Assert.Null(await client.CommandAsync(new SetProfileMessage("performance"), timeout.Token));
            Assert.Null(await client.CommandAsync(new SetModeMessage(FanMode.Smart), timeout.Token));
            var smart = await client.StatusAsync(timeout.Token);
            Assert.Equal(("smart", "performance", 5, 54), (smart.Mode, smart.Profile, smart.FanLevel, smart.CpuC));
            Assert.Null(await client.CommandAsync(new SetLevelMessage(2), timeout.Token));
            var manual = await client.StatusAsync(timeout.Token);
            Assert.Equal(("manual", 2), (manual.Mode, manual.FanLevel));
            Assert.Null(await client.CommandAsync(new SetModeMessage(FanMode.Bios), timeout.Token));
            AssertBios(await client.StatusAsync(timeout.Token));

            Assert.Null(await client.CommandAsync(new SetLevelMessage(5), timeout.Token));
            // Traffic that isn't a heartbeat must not prolong an active lease, even when busy.
            while ((await client.StatusAsync(timeout.Token)).FanController != "bios")
                await Task.Delay(20, timeout.Token);
            Assert.Equal(0x80, ecu.Read(EcRegisters.FanControl));
            Assert.Contains("Heartbeat expired", events);
            Assert.NotNull(await client.CommandAsync(new SetLevelMessage(2), timeout.Token));
            await client.HeartbeatAsync(timeout.Token);
            AssertBios(await client.StatusAsync(timeout.Token));

            Assert.Null(await client.CommandAsync(new SetLevelMessage(2), timeout.Token));
            client.Dispose();
            await UntilAsync(() => ecu.Read(EcRegisters.FanControl) == 0x80, timeout.Token);
            Assert.Contains("Client disconnected", events);
            AssertBios(await client.ConnectAsync(timeout.Token));
            client.Dispose();

            // Dribble a partial frame on a real pipe. It cannot keep ownership or hold the server forever.
            using (var stalled = NewClient())
            {
                await stalled.ConnectAsync(timeout.Token);
                await RoundTrip(new HelloMessage("stall"));
                await RoundTrip(new HeartbeatMessage(0));
                Assert.IsType<AckMessage>(await RoundTrip(new SetLevelMessage(2)));
                await stalled.WriteAsync("{\"type\":"u8.ToArray(), timeout.Token);
                await UntilAsync(() => ecu.Read(EcRegisters.FanControl) == 0x80, timeout.Token);
                // Keep raw handle open and ensure worker eventually accepts another connection.
                AssertBios(await client.ConnectAsync(timeout.Token));

                async Task<IpcMessage?> RoundTrip(IpcMessage value)
                {
                    await IpcPipe.WriteMessageAsync(stalled, value, timeout.Token);
                    return await IpcPipe.ReadMessageAsync(stalled, cancellationToken: timeout.Token);
                }
            }
            await client.HeartbeatAsync(timeout.Token);
            Assert.Null(await client.CommandAsync(new SetLevelMessage(5), timeout.Token));
            await stop.CancelAsync();
            await run.WaitAsync(timeout.Token);
            Assert.Equal(0x80, ecu.Read(EcRegisters.FanControl));
            Assert.Contains("BIOS hand-back verified (0x80).", events);
            Assert.Equal(new byte[] { EcRegisters.FanControl }, ecu.WriteCounts.Keys);
        }
        finally
        {
            client.Dispose();
            await stop.CancelAsync();
            await run.WaitAsync(TimeSpan.FromSeconds(3));
        }
    }

    private static async Task UntilAsync(Func<bool> ready, CancellationToken cancel)
    {
        while (!ready()) await Task.Delay(20, cancel);
    }

    private static void AssertBios(StatusMessage status)
    {
        Assert.True(status.TelemetryValid);
        Assert.Equal(("bios", "bios", 128), (status.Mode, status.FanController, status.FanLevel));
    }
}
