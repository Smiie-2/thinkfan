using ThinkFan.Core.Ec;
using ThinkFan.Core.Hardware;
using ThinkFan.Core.Simulation;
using Xunit;

namespace ThinkFan.WriteTest.Tests;

/// <summary>
/// Safety rules: a hot sample aborts and hands back, consecutive read failures abort and hand back,
/// a throwing write aborts and hands back, and the hand-back is always the last 0x2F write.
/// </summary>
public sealed class SafetyAbortTests
{
    [Fact]
    public void A_hot_sample_aborts_the_run_and_hands_the_fan_back()
    {
        var rig = new WriteTestRig();

        // Once sampling starts, push the CPU sensor past the 75 °C abort limit.
        rig.Clock.OnSleep = () => rig.Ecu.Write(0x78, 90);

        var report = rig.Run();

        Assert.StartsWith("aborted:", report.OverallVerdict);
        Assert.Contains("75", report.AbortReason);
        Assert.Contains(report.SafetyEvents, e => e.Contains("handing the fan back to the BIOS"));
        Assert.True(report.HandBackConfirmed);

        // The last 0x2F write is the hand-back, and the EC holds BIOS mode.
        Assert.Equal(FanLevel.BiosAuto.Raw, rig.FanControlWrites[^1]);
        Assert.Equal(FanLevel.BiosAuto.Raw, rig.Ecu.Read(EcRegisters.FanControl));
    }

    [Fact]
    public void A_hot_sample_in_the_second_step_keeps_the_first_step_in_the_report()
    {
        var rig = new WriteTestRig();
        var sleeps = 0;

        // Level 2 runs first (20 samples, 19 sleeps); heat the machine only once step 2 is sampling.
        rig.Clock.OnSleep = () =>
        {
            if (++sleeps < 25) return;
            rig.Ecu.Write(0x78, 88);
        };

        var report = rig.Run();

        Assert.StartsWith("aborted:", report.OverallVerdict);
        Assert.Contains(report.Steps, s => s.Kind == "level" && s.RequestedLevel == "Level2");
        Assert.True(report.HandBackConfirmed);
        Assert.Equal(FanLevel.BiosAuto.Raw, rig.FanControlWrites[^1]);
    }

    [Fact]
    public void Three_consecutive_read_failures_abort_and_hand_back()
    {
        var rig = new WriteTestRig();
        var sleeps = 0;

        // Preflight and the two level writes work; the bus then starts failing every read.
        rig.Clock.OnSleep = () =>
        {
            if (++sleeps == 1) rig.Transport.FailAllReads = true;
        };

        var report = rig.Run();

        Assert.StartsWith("aborted:", report.OverallVerdict);
        Assert.Contains("consecutive EC read failures", report.AbortReason);

        // ThinkPadFan cannot verify the fan select while reads fail, so the normal path throws; the
        // controller then falls back to a bare 0x2F write. The write lands, the read-back cannot
        // confirm it, and the report says so instead of pretending.
        Assert.Equal(FanLevel.BiosAuto.Raw, rig.FanControlWrites[^1]);
        Assert.False(report.HandBackConfirmed);
        Assert.Contains(report.SafetyEvents, e => e.Contains("hand-back was not confirmed"));
    }

    [Fact]
    public void A_write_that_throws_aborts_and_the_hand_back_still_runs()
    {
        var rig = new WriteTestRig();

        // Fail the first 0x2F write of the run (level 2). The hand-back must still go out, so only
        // one write fails.
        rig.Transport.FailNextWrites(1);

        var report = rig.Run();

        Assert.StartsWith("aborted:", report.OverallVerdict);
        Assert.Contains("EC write failed", report.AbortReason);
        Assert.Contains(report.SafetyEvents, e => e.Contains("write to 0x2F failed"));
        Assert.True(report.HandBackConfirmed);

        // ThinkPadFan selects fan 1 first, so the very first write is the 0x31 select; the level
        // write is what throws. Either way level 2 never landed and the hand-back did.
        Assert.DoesNotContain(FanLevel.Level2.Raw, rig.FanControlWrites);
        Assert.Equal(FanLevel.BiosAuto.Raw, rig.FanControlWrites[^1]);
        Assert.Equal(FanLevel.BiosAuto.Raw, rig.Ecu.Read(EcRegisters.FanControl));
    }

    [Fact]
    public void A_permanently_broken_write_path_leaves_the_hand_back_unconfirmed()
    {
        var rig = new WriteTestRig();
        rig.Transport.FailAllWrites = true;

        var report = rig.Run();

        Assert.StartsWith("aborted:", report.OverallVerdict);
        Assert.False(report.HandBackConfirmed);
        Assert.Contains(report.SafetyEvents, e => e.Contains("hand-back was not confirmed"));
        Assert.Empty(rig.Transport.WriteLog);
    }

    [Fact]
    public void Hand_back_is_retried_after_a_competing_writer_steals_the_register()
    {
        // A sticky EC: every 0x80 write is immediately replaced by level 5, so a single attempt
        // cannot verify. The retry must keep trying and then report the truth.
        var ecu = new SimulatedEc(new SimulatedEcOptions { DttOverrideInterval = null, IdleTemperatureC = 40 });
        var sticky = new StickyLevelTransport(ecu, levelAfterBiosWrite: FanLevel.Level5.Raw);

        var fan = new ThinkPadFan(sticky, new ThinkPadFanOptions
        {
            Sleep = _ => { },
            SelectSettleDelay = TimeSpan.Zero,
            WriteRetryDelay = TimeSpan.Zero,
            WriteAttempts = 1,
        });

        var controller = new HandBackController(fan, sleep: _ => { }, attempts: 3, retryDelay: TimeSpan.Zero);

        var confirmed = controller.Ensure();

        Assert.False(confirmed);
        Assert.Equal(3, controller.AttemptCount);
        Assert.Equal(3, sticky.BiosWriteAttempts);
        Assert.False(controller.Confirmed);
    }

    [Fact]
    public void Hand_back_succeeds_on_a_later_attempt_when_the_competing_writer_stops()
    {
        var ecu = new SimulatedEc(new SimulatedEcOptions { DttOverrideInterval = null, IdleTemperatureC = 40 });
        var sticky = new StickyLevelTransport(ecu, levelAfterBiosWrite: FanLevel.Level5.Raw)
        {
            StealCount = 1,   // DTT wins the race exactly once
        };

        var fan = new ThinkPadFan(sticky, new ThinkPadFanOptions
        {
            Sleep = _ => { },
            SelectSettleDelay = TimeSpan.Zero,
            WriteRetryDelay = TimeSpan.Zero,
            WriteAttempts = 1,
        });

        var controller = new HandBackController(fan, sleep: _ => { }, attempts: 3, retryDelay: TimeSpan.Zero);

        Assert.True(controller.Ensure());
        Assert.Equal(2, controller.AttemptCount);
        Assert.True(controller.Confirmed);
    }

    [Fact]
    public void Hand_back_is_latched_and_never_writes_twice()
    {
        var ecu = new SimulatedEc(new SimulatedEcOptions { DttOverrideInterval = null, IdleTemperatureC = 40 });
        var transport = new FakeEcTransport(ecu);
        var fan = new ThinkPadFan(transport, new ThinkPadFanOptions
        {
            Sleep = _ => { },
            SelectSettleDelay = TimeSpan.Zero,
            WriteRetryDelay = TimeSpan.Zero,
        });

        var controller = new HandBackController(fan, sleep: _ => { });

        Assert.True(controller.Ensure());
        var afterFirst = transport.WriteLog.Count(w => w.Register == EcRegisters.FanControl);

        Assert.True(controller.Ensure());
        Assert.True(controller.Ensure());

        Assert.Equal(afterFirst, transport.WriteLog.Count(w => w.Register == EcRegisters.FanControl));
        Assert.True(controller.IsClosed);
    }

    /// <summary>Transport that replaces a 0x80 write with a level, optionally only for a while.</summary>
    private sealed class StickyLevelTransport : IEcTransport
    {
        private readonly SimulatedEc _ecu;
        private readonly byte _levelAfterBiosWrite;

        public StickyLevelTransport(SimulatedEc ecu, byte levelAfterBiosWrite)
        {
            _ecu = ecu;
            _levelAfterBiosWrite = levelAfterBiosWrite;
            _ecu.Write(EcRegisters.FanControl, FanLevel.Level5.Raw);
        }

        /// <summary>How many 0x80 writes the "other writer" undoes; null = all of them.</summary>
        public int? StealCount { get; init; }

        public int BiosWriteAttempts { get; private set; }

        public string Name => "sticky";

        public bool IsOpen { get; private set; }

        public void Open() => IsOpen = true;

        public byte ReadByte(byte register) => _ecu.Read(register);

        public void WriteByte(byte register, byte value)
        {
            _ecu.Write(register, value);

            if (register != EcRegisters.FanControl || value != FanLevel.BiosAuto.Raw) return;

            BiosWriteAttempts++;
            if (StealCount is { } limit && BiosWriteAttempts > limit) return;

            _ecu.Write(EcRegisters.FanControl, _levelAfterBiosWrite);
        }

        public void Dispose() { }
    }
}
