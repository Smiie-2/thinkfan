using System.Runtime.Versioning;
using System.Security.Principal;
using ThinkFan.Core.Ec;
using ThinkFan.Core.Simulation;
using ThinkFan.Ipc;
using ThinkFan.Service;
using Xunit;

namespace ThinkFan.Service.Tests;

/// <summary>
/// Exercises threshold editing and the client session loop over a real named pipe, with the same
/// transport path the packaged app uses. Nothing here can reach hardware.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class LiveProtocolTests
{
    [Fact]
    public async Task Threshold_edits_are_validated_and_the_session_heartbeats_on_its_own()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Windows only.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        using var identity = WindowsIdentity.GetCurrent();
        var sid = identity.User!.Value;
        var name = $"thinkfan-live-{Guid.NewGuid():N}";
        var sddl = $"O:{sid}D:P(D;;GA;;;NU)(D;;GA;;;AN)(A;;0x0012019b;;;{sid})";
        await using var server = LocalServicePipe.CreateNative(name, sddl);

        var ecu = new SimulatedEc(new SimulatedEcOptions { DttOverrideInterval = null, IdleTemperatureC = 54 });
        using var ports = ecu.CreatePortIo(EcPortLayout.Type2Classic);
        using var plantTimer = new PeriodicTimer(TimeSpan.FromMilliseconds(50));
        var plant = Task.Run(async () =>
        {
            try
            {
                while (await plantTimer.WaitForNextTickAsync(stop.Token))
                {
                    ecu.Advance(TimeSpan.FromMilliseconds(50));
                }
            }
            catch (OperationCanceledException) { }
        });
        var ec = new AcpiEcTransport(ports, new EcTransportOptions
        {
            Layouts = [EcPortLayout.Type2Classic], RequireOutputBufferFull = true,
            UseEcMutex = false, Sleep = _ => { },
        });
        ec.Open();
        using var fan = ReleaseEcTransport.CreateFan(ec, true);
        var opts = new ServiceOptions(true)
        {
            HeartbeatTimeout = TimeSpan.FromMilliseconds(900),
            PollInterval = TimeSpan.FromMilliseconds(40),
            FrameTimeout = TimeSpan.FromMilliseconds(2000),
        };
        var worker = new PipeWorker(new FanSession(fan, opts, () => null), opts);
        var run = worker.RunAsync(server, stop.Token);

        var session = FanServiceSession.ForTesting(() => FanServiceClient.ForFixture(name, new SecurityIdentifier(sid)),
            TimeSpan.FromMilliseconds(250));
        StatusMessage? latest = null;
        session.StatusReceived += (_, s) => latest = s;
        session.Start();

        try
        {
            await UntilAsync(() => session.State == ServiceConnectionState.Connected, timeout.Token);

            // Immediate command right after Connected must succeed without waiting for the first poll tick.
            Assert.Null(await session.CommandAsync(new SetModeMessage(FanMode.Smart), timeout.Token));
            Assert.Null(await session.CommandAsync(new SetProfileMessage("balanced"), timeout.Token));

            // No explicit heartbeat from the test: the session's own loop must keep the lease alive
            // past the service's 900 ms timeout.
            await Task.Delay(2500, timeout.Token);
            Assert.Equal(ServiceConnectionState.Connected, session.State);
            Assert.True(session.LastStatus!.TelemetryValid);

            await UntilAsync(() => latest is { Thresholds: not null }, timeout.Token);
            Assert.Equal(56, latest!.Thresholds!["balanced"]);
            Assert.Equal(56, latest.ThresholdC);

            Assert.Null(await session.CommandAsync(new SetThresholdMessage("balanced", 70), timeout.Token));
            await UntilAsync(() => latest?.ThresholdC == 70, timeout.Token);
            Assert.Equal(70, latest!.Thresholds!["balanced"]);

            // Out-of-band values and unknown profiles are refused by the service, not clamped.
            Assert.Equal("invalid-threshold",
                Assert.IsType<ErrorMessage>(await session.CommandAsync(new SetThresholdMessage("balanced", 40), timeout.Token)).Code);
            Assert.Equal("invalid-threshold",
                Assert.IsType<ErrorMessage>(await session.CommandAsync(new SetThresholdMessage("balanced", 90), timeout.Token)).Code);
            Assert.Equal("invalid-threshold",
                Assert.IsType<ErrorMessage>(await session.CommandAsync(new SetThresholdMessage("custom", 60), timeout.Token)).Code);

            // Multi-point % curve update round-trips and translates to backend EC levels.
            var customCurve = new FanCurveDto([new(34, 50), new(55, 75), new(75, 100)], HysteresisC: 2);
            Assert.Null(await session.CommandAsync(new SetCurveMessage("balanced", customCurve), timeout.Token));
            await UntilAsync(() => latest is { Mode: "smart", FanLevel: 4 }, timeout.Token);
            Assert.Equal(3, latest!.Curves!["balanced"].Points.Count);

            // Level writes outside {0..7, 0x40} stay refused; 0..7 and 0x40 (64) work.
            Assert.Equal("invalid-level",
                Assert.IsType<ErrorMessage>(await session.CommandAsync(new SetLevelMessage(8), timeout.Token)).Code);
            Assert.Equal("invalid-level",
                Assert.IsType<ErrorMessage>(await session.CommandAsync(new SetLevelMessage(128), timeout.Token)).Code);
            Assert.Null(await session.CommandAsync(new SetLevelMessage(0x40), timeout.Token));
            await UntilAsync(() => latest is { Mode: "manual", FanLevel: 0x40 }, timeout.Token);
            Assert.Null(await session.CommandAsync(new SetLevelMessage(0), timeout.Token));
            await UntilAsync(() => latest is { Mode: "manual", FanLevel: 0 }, timeout.Token);
            Assert.Null(await session.CommandAsync(new SetLevelMessage(2), timeout.Token));
            await UntilAsync(() => latest is { Mode: "manual", FanLevel: 2 }, timeout.Token);

            // Selecting profiles while in Manual mode with an advancing plant must not change the mode or hand the fan back.
            foreach (var profile in new[] { "performance", "silent" })
            {
                Assert.Null(await session.CommandAsync(new SetProfileMessage(profile), timeout.Token));
                await UntilAsync(() => latest?.Profile == profile, timeout.Token);
                Assert.Equal("manual", latest!.Mode);
                Assert.Equal(2, latest.FanLevel);
                Assert.Equal("thinkfan", latest.FanController);
                Assert.Null(latest.Notice);
            }

            Assert.Null(await session.CommandAsync(new SetModeMessage(FanMode.Bios), timeout.Token));
            await UntilAsync(() => latest?.FanController == "bios", timeout.Token);
            Assert.Equal(0x80, ecu.Read(EcRegisters.FanControl));

            // Dropping the client must release the fan to firmware.
            session.Dispose();
            await UntilAsync(() => ecu.Read(EcRegisters.FanControl) == 0x80, timeout.Token);

            // A reconnecting client must not re-take control by itself.
            using var second = FanServiceSession.ForTesting(() => FanServiceClient.ForFixture(name, new SecurityIdentifier(sid)),
                TimeSpan.FromMilliseconds(250));
            second.StatusReceived += (_, s) => latest = s;
            second.Start();
            await UntilAsync(() => second.LastStatus is { TelemetryValid: true }, timeout.Token);
            Assert.Equal("bios", second.LastStatus!.Mode);
            Assert.Equal(0x80, ecu.Read(EcRegisters.FanControl));
            second.Dispose();
        }
        finally
        {
            session.Dispose();
            await stop.CancelAsync();
            await run.WaitAsync(TimeSpan.FromSeconds(5));
            plantTimer.Dispose();
            await plant;
        }
    }

    [Fact]
    public async Task Fixture_client_rejects_a_pipe_owned_by_another_identity()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Windows only.");
        using var identity = WindowsIdentity.GetCurrent();
        var sid = identity.User!.Value;
        var name = $"thinkfan-mismatch-{Guid.NewGuid():N}";
        var sddl = $"O:{sid}D:P(A;;0x0012019b;;;{sid})";
        await using var server = LocalServicePipe.CreateNative(name, sddl);
        // "Everyone" is never the owner of this pipe, so the owner check must reject it.
        var everyone = new SecurityIdentifier(WellKnownSidType.WorldSid, null);
        using var client = FanServiceClient.ForFixture(name, everyone);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => client.ConnectAsync());
    }

    private static async Task UntilAsync(Func<bool> ready, CancellationToken cancel)
    {
        while (!ready()) await Task.Delay(25, cancel);
    }

    [Theory]
    [InlineData("silent", 44, false)] [InlineData("silent", 45, true)] [InlineData("silent", 75, true)]
    [InlineData("silent", 76, false)] [InlineData("balanced", 56, true)] [InlineData("performance", 45, true)]
    [InlineData("custom", 60, false)] [InlineData("", 60, false)]
    public void Threshold_policy_bounds_are_exact(string id, int value, bool valid) =>
        Assert.Equal(valid, BoostThresholdPolicy.IsValid(id, value));
}
