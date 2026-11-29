using ThinkFan.Core.Ec;
using ThinkFan.Core.Simulation;
using Xunit;

namespace ThinkFan.WriteTest.Tests;

/// <summary>
/// End-to-end runs against the simulated EC: a responsive fan is reported controllable, a fan that
/// ignores the level is reported not controllable, and the report's structure is right either way.
/// </summary>
public sealed class RunBehaviourTests
{
    [Fact]
    public void A_responsive_fan_is_reported_controllable()
    {
        var rig = new WriteTestRig();

        var report = rig.Run();

        Assert.Equal("fan controllable", report.OverallVerdict);
        Assert.True(report.PreflightPassed);
        Assert.True(report.HandBackConfirmed);
        Assert.True(report.IsControllable);
        Assert.All(report.Steps.Where(s => s.Kind == "level"), s => Assert.True(s.Follows));
    }

    [Fact]
    public void Level_2_then_level_5_raise_the_rpm_monotonically()
    {
        var rig = new WriteTestRig();

        var report = rig.Run();

        var level2 = report.Steps.Single(s => s.RequestedLevel == "Level2");
        var level5 = report.Steps.Single(s => s.RequestedLevel == "Level5");

        Assert.NotNull(level2.TailRpmAverage);
        Assert.NotNull(level5.TailRpmAverage);
        Assert.True(level5.TailRpmAverage > level2.TailRpmAverage,
            $"level 5 ({level5.TailRpmAverage}) should spin faster than level 2 ({level2.TailRpmAverage})");
    }

    [Fact]
    public void A_fan_that_ignores_the_level_is_reported_not_controllable()
    {
        // A transport whose 0x2F writes never stick: the read-back cannot match, so no step follows.
        var ecu = new SimulatedEc(new SimulatedEcOptions { DttOverrideInterval = null, IdleTemperatureC = 40 });
        var stuck = new StuckLevelTransport(ecu, FanLevel.Level1.Raw);

        var runner = new WriteTestRunner(
            new[] { new WriteTestTransportCandidate("stuck", () => stuck) },
            new WriteTestOptions
            {
                AssumeYes = true,
                LevelSeconds = 20,
                HandBackSeconds = 15,
                FanOptions = new Core.Hardware.ThinkPadFanOptions
                {
                    Sleep = _ => { },
                    SelectSettleDelay = TimeSpan.Zero,
                    WriteRetryDelay = TimeSpan.Zero,
                    WriteAttempts = 1,
                },
            },
            new FakeWriteTestClock(ecu),
            new StubElevation(true),
            new StubProcessLister(Array.Empty<string>()),
            new StubMachineInfo(),
            new StubConfirmation(true));

        var report = runner.Run();

        Assert.Equal("not controllable", report.OverallVerdict);
        Assert.False(report.IsControllable);
        Assert.All(report.Steps.Where(s => s.Kind == "level"), s => Assert.False(s.ReadBackMatched));
        Assert.All(report.Steps.Where(s => s.Kind == "level"), s => Assert.False(s.Follows));
    }

    [Fact]
    public void A_fan_that_reads_back_but_never_moves_is_not_controllable()
    {
        // Accept every 0x2F write (so read-back matches) but keep the RPM fixed: the direction
        // verdict must fail on the RPM delta, not on the read-back.
        var ecu = new SimulatedEc(new SimulatedEcOptions { DttOverrideInterval = null, IdleTemperatureC = 40 });
        var frozen = new FixedRpmTransport(ecu, rpm: 2000);

        var runner = new WriteTestRunner(
            new[] { new WriteTestTransportCandidate("frozen", () => frozen) },
            new WriteTestOptions
            {
                AssumeYes = true,
                LevelSeconds = 20,
                HandBackSeconds = 15,
                FanOptions = new Core.Hardware.ThinkPadFanOptions
                {
                    Sleep = _ => { },
                    SelectSettleDelay = TimeSpan.Zero,
                    WriteRetryDelay = TimeSpan.Zero,
                    WriteAttempts = 1,
                },
            },
            new FakeWriteTestClock(ecu),
            new StubElevation(true),
            new StubProcessLister(Array.Empty<string>()),
            new StubMachineInfo(),
            new StubConfirmation(true));

        var report = runner.Run();

        var levels = report.Steps.Where(s => s.Kind == "level").ToList();
        Assert.All(levels, s => Assert.True(s.ReadBackMatched));
        Assert.All(levels, s => Assert.False(s.Follows));
        Assert.Equal("not controllable", report.OverallVerdict);
    }

    [Fact]
    public void The_run_ends_with_the_fan_in_bios_mode()
    {
        var rig = new WriteTestRig();

        var report = rig.Run();

        Assert.Equal(FanLevel.BiosAuto.Raw, rig.Ecu.Read(EcRegisters.FanControl));
        Assert.True(report.HandBackConfirmed);
        Assert.Equal(FanLevel.BiosAuto.Raw, rig.FanControlWrites[^1]);
    }

    [Fact]
    public void The_start_state_records_the_original_level_and_rpm()
    {
        var ecu = new SimulatedEc(new SimulatedEcOptions { DttOverrideInterval = null, IdleTemperatureC = 40 });
        ecu.Write(EcRegisters.FanControl, FanLevel.Level4.Raw);

        var transport = new FakeEcTransport(ecu);
        var clock = new FakeWriteTestClock(ecu);
        var runner = new WriteTestRunner(
            new[] { new WriteTestTransportCandidate("simulated", () => transport) },
            new WriteTestOptions { AssumeYes = true, LevelSeconds = 2, HandBackSeconds = 2 },
            clock,
            new StubElevation(true),
            new StubProcessLister(Array.Empty<string>()),
            new StubMachineInfo(),
            new StubConfirmation(true));

        var report = runner.Run();

        Assert.Equal(FanLevel.Level4.Raw, report.StartControl);
        Assert.Equal("Level4", report.StartControlText);
        Assert.NotNull(report.StartState);
        Assert.Equal(FanLevel.Level4.Raw, report.StartState!.ReadBackControl);
    }

    [Fact]
    public void Samples_are_one_per_simulated_second_for_each_step()
    {
        var rig = new WriteTestRig(configure: o => o with
        {
            LevelSeconds = 6,
            HandBackSeconds = 4,
        });

        var report = rig.Run();

        Assert.Equal(6, report.Steps[0].Samples.Count);
        Assert.Equal(6, report.Steps[1].Samples.Count);
        Assert.Equal(4, report.Steps[2].Samples.Count);
        Assert.Equal(new[] { 1, 2, 3, 4, 5, 6 }, report.Steps[0].Samples.Select(s => s.Index).ToArray());
    }

    [Fact]
    public void The_simulated_run_only_advances_time_through_the_injected_clock()
    {
        var rig = new WriteTestRig();

        var report = rig.Run();

        // 20 + 20 + 15 samples means 19 + 19 + 14 inter-sample sleeps of one second.
        Assert.Equal(TimeSpan.FromSeconds(52), rig.Clock.Slept);
        Assert.True(report.DurationSeconds >= 52);
    }

    [Fact]
    public void Level_writes_happen_before_the_first_sample_of_each_step()
    {
        var rig = new WriteTestRig();

        _ = rig.Run();

        // The hand-back step uses the latched controller, so the finally block adds nothing: the
        // 0x2F writes are exactly level 2, level 5, one hand-back.
        Assert.Equal(
            new byte[] { FanLevel.Level2.Raw, FanLevel.Level5.Raw, FanLevel.BiosAuto.Raw },
            rig.FanControlWrites.ToArray());
    }

    /// <summary>EC whose fan-control writes are accepted by the bus but never take effect.</summary>
    private sealed class StuckLevelTransport : IEcTransport
    {
        private readonly SimulatedEc _ecu;
        private readonly byte _stuckValue;

        public StuckLevelTransport(SimulatedEc ecu, byte stuckValue)
        {
            _ecu = ecu;
            _stuckValue = stuckValue;
            _ecu.Write(EcRegisters.FanControl, stuckValue);
        }

        public string Name => "stuck";
        public bool IsOpen { get; private set; }
        public void Open() => IsOpen = true;
        public byte ReadByte(byte register) => _ecu.Read(register);

        public void WriteByte(byte register, byte value)
        {
            // The write is accepted without error but the register never changes.
            if (register == EcRegisters.FanControl && value != _stuckValue) return;
            _ecu.Write(register, value);
        }

        public void Dispose() { }
    }

    /// <summary>EC whose RPM word always reports the same value whatever the level.</summary>
    private sealed class FixedRpmTransport : IEcTransport
    {
        private readonly SimulatedEc _ecu;
        private readonly int _rpm;

        public FixedRpmTransport(SimulatedEc ecu, int rpm)
        {
            _ecu = ecu;
            _rpm = rpm;
        }

        public string Name => "fixed-rpm";
        public bool IsOpen { get; private set; }
        public void Open() => IsOpen = true;

        public byte ReadByte(byte register) => register switch
        {
            EcRegisters.FanRpmLow => (byte)(_rpm & 0xFF),
            EcRegisters.FanRpmHigh => (byte)((_rpm >> 8) & 0xFF),
            _ => _ecu.Read(register),
        };

        public void WriteByte(byte register, byte value) => _ecu.Write(register, value);

        public void Dispose() { }
    }
}
