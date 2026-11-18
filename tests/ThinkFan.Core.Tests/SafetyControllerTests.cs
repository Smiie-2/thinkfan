using ThinkFan.Core.Ec;
using ThinkFan.Core.Hardware;
using ThinkFan.Core.Profiles;
using ThinkFan.Core.Safety;
using Xunit;

namespace ThinkFan.Core.Tests;

/// <summary>
/// Safety-controller tests: the 105 °C failsafe, watchdog re-assert, heartbeat loss, EC faults and
/// the guaranteed hand-back to the BIOS.
/// </summary>
public class SafetyControllerTests
{
    /// <summary>A clock the test advances by hand.</summary>
    private sealed class FakeClock
    {
        public TimeSpan Now { get; private set; } = TimeSpan.FromSeconds(1);
        public void Advance(TimeSpan delta) => Now += delta;
        public TimeSpan Read() => Now;
    }

    private static (ThinkPadFan Fan, SafetyController Safety, FakeClock Clock) CreateSafety(
        Action<SafetyOptions>? configure = null)
    {
        var (fan, _, _) = TestRig.CreateFakeFan(new Simulation.SimulatedEcOptions { DttOverrideInterval = null });
        var clock = new FakeClock();

        var options = new SafetyOptions
        {
            Clock = clock.Read,
            HeartbeatTimeout = TimeSpan.FromSeconds(15),
            WatchdogInterval = TimeSpan.FromSeconds(3),
        };

        configure?.Invoke(options);
        var safety = new SafetyController(fan, options);
        return (fan, safety, clock);
    }

    [Fact]
    public void Assert_writes_the_level_and_takes_ownership()
    {
        var (fan, safety, _) = CreateSafety();

        safety.Assert(FanLevel.Level3);

        Assert.Equal(FanLevel.Level3, fan.ReadControl());
        Assert.Equal(FanOwner.Controller, safety.Owner);
        Assert.False(safety.HandedBackToBios);
    }

    [Fact]
    public void Failsafe_temperature_engages_the_failsafe_and_forces_maximum()
    {
        var (fan, safety, _) = CreateSafety();

        var engaged = safety.Observe(105.0);

        Assert.True(engaged);
        Assert.True(safety.IsFailsafeEngaged);
        Assert.Equal(FanLevel.Level7, fan.ReadControl());
        Assert.Contains(safety.Events, e => e.Kind == "failsafe-engage");
    }

    [Fact]
    public void Failsafe_ignores_requested_levels_while_engaged()
    {
        var (fan, safety, _) = CreateSafety();

        safety.Observe(110);
        var applied = safety.Assert(FanLevel.Off);

        Assert.Equal(FanLevel.Level7, applied);
        Assert.Equal(FanLevel.Level7, fan.ReadControl());
    }

    [Fact]
    public void Failsafe_holds_below_the_release_temperature_and_releases_under_it()
    {
        var (fan, safety, _) = CreateSafety();

        safety.Observe(106);

        Assert.True(safety.Observe(100));     // still inside the hold band (release at 95)
        Assert.True(safety.IsFailsafeEngaged);

        Assert.False(safety.Observe(90));     // under 95: release
        Assert.False(safety.IsFailsafeEngaged);

        // Releasing hands the fan back to the BIOS so the caller's curve can take over again.
        Assert.Equal(FanLevel.BiosAuto, fan.ReadControl());
        Assert.Contains(safety.Events, e => e.Kind == "failsafe-release");
    }

    [Fact]
    public void Assert_with_a_hot_temperature_engages_the_failsafe()
    {
        var (fan, safety, _) = CreateSafety();

        var applied = safety.Assert(FanLevel.Level1, temperatureC: 107);

        Assert.Equal(FanLevel.Level7, applied);
        Assert.True(safety.IsFailsafeEngaged);
        Assert.Equal(FanLevel.Level7, fan.ReadControl());
    }

    [Fact]
    public void Failsafe_write_failure_hands_the_fan_to_the_bios()
    {
        var (fan, transport, _) = TestRig.CreateFakeFan(new Simulation.SimulatedEcOptions
        {
            DttOverrideInterval = null,
        });
        var clock = new FakeClock();
        var safety = new SafetyController(fan, new SafetyOptions { Clock = clock.Read });

        transport.FailAllWrites = true;

        safety.Observe(110);

        Assert.True(safety.HandedBackToBios);
        Assert.Contains(safety.Events, e => e.Kind == "failsafe-write-failed");
    }

    [Fact]
    public void Watchdog_reasserts_after_dtt_overwrites_the_register()
    {
        var (fan, safety, clock) = CreateSafety();
        safety.Assert(FanLevel.Level4);

        // Intel DTT/LITSSVC resets the register to BIOS mode.
        fan.SetControl(FanLevel.BiosAuto);
        clock.Advance(TimeSpan.FromSeconds(4));

        Assert.True(safety.Tick());

        Assert.Equal(FanLevel.Level4, fan.ReadControl());
        Assert.Contains(safety.Events, e => e.Kind == "level-overridden");
    }

    [Fact]
    public void Watchdog_waits_for_its_interval_before_checking()
    {
        var (fan, safety, clock) = CreateSafety();
        safety.Assert(FanLevel.Level4);

        fan.SetControl(FanLevel.BiosAuto);
        clock.Advance(TimeSpan.FromSeconds(1));   // inside the 3 s watchdog interval

        Assert.True(safety.Tick());
        Assert.Equal(FanLevel.BiosAuto, fan.ReadControl());   // not re-asserted yet

        clock.Advance(TimeSpan.FromSeconds(3));
        Assert.True(safety.Tick());
        Assert.Equal(FanLevel.Level4, fan.ReadControl());
    }

    [Fact]
    public void Heartbeat_loss_hands_the_fan_back_to_the_bios()
    {
        var (fan, safety, clock) = CreateSafety();
        safety.Heartbeat();
        safety.Assert(FanLevel.Level5);

        clock.Advance(TimeSpan.FromSeconds(20));   // beyond the 15 s heartbeat timeout

        Assert.False(safety.Tick());

        Assert.Equal(FanLevel.BiosAuto, fan.ReadControl());
        Assert.Equal(FanOwner.Bios, safety.Owner);
        Assert.True(safety.HandedBackToBios);
        Assert.Contains(safety.Events, e => e.Kind == "heartbeat-lost");
    }

    [Fact]
    public void Heartbeat_keeps_control_alive()
    {
        var (_, safety, clock) = CreateSafety();
        safety.Heartbeat();
        safety.Assert(FanLevel.Level2);

        for (var i = 0; i < 10; i++)
        {
            clock.Advance(TimeSpan.FromSeconds(5));
            safety.Heartbeat();
            Assert.True(safety.Tick());
        }

        Assert.Equal(FanOwner.Controller, safety.Owner);
    }

    [Fact]
    public void Repeated_read_failures_hand_the_fan_back()
    {
        var (fan, transport, _) = TestRig.CreateFakeFan(new Simulation.SimulatedEcOptions { DttOverrideInterval = null });
        var clock = new FakeClock();
        var safety = new SafetyController(fan, new SafetyOptions
        {
            Clock = clock.Read,
            WatchdogInterval = TimeSpan.Zero,
            MaxConsecutiveReadFailures = 3,
        });

        safety.Assert(FanLevel.Level3);
        transport.FailAllReads = true;

        // Each Tick hits the failing read once.
        Assert.True(safety.Tick());
        Assert.True(safety.Tick());
        Assert.False(safety.Tick());          // third consecutive failure

        Assert.True(safety.HandedBackToBios);
        Assert.Contains(safety.Events, e => e.Kind == "ec-read-failed");
    }

    [Fact]
    public void HandBack_writes_0x80_and_records_the_reason()
    {
        var (fan, safety, _) = CreateSafety();
        safety.Assert(FanLevel.Level6);

        Assert.True(safety.HandBack(SafetyExitReason.Shutdown));

        Assert.Equal(FanLevel.BiosAuto, fan.ReadControl());
        Assert.Equal(FanOwner.Bios, safety.Owner);
        Assert.Contains(safety.Events, e => e.Kind == "hand-back" && e.Detail.Contains("Shutdown"));
    }

    [Fact]
    public void Dispose_hands_back_to_the_bios()
    {
        var (fan, safety, _) = CreateSafety();
        safety.Assert(FanLevel.Level6);

        safety.Dispose();

        Assert.Equal(FanLevel.BiosAuto, fan.ReadControl());
        Assert.True(safety.HandedBackToBios);
    }

    [Fact]
    public void HandBack_is_idempotent()
    {
        var (_, safety, _) = CreateSafety();
        safety.Assert(FanLevel.Level2);

        Assert.True(safety.HandBack(SafetyExitReason.Shutdown));
        Assert.True(safety.HandBack(SafetyExitReason.Shutdown));

        Assert.Single(safety.Events, e => e.Kind == "hand-back");
    }

    [Fact]
    public void Failsafe_profile_is_maximum_but_never_the_undocumented_0x40_by_default()
    {
        var (_, safety, _) = CreateSafety();
        safety.Observe(110);

        Assert.Equal(FanLevel.Level7, safety.AssertedLevel);
        Assert.NotEqual(FanLevel.FullSpeed, safety.AssertedLevel);
    }
}
