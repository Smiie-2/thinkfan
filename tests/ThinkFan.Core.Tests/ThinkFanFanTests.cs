using ThinkFan.Core.Ec;
using ThinkFan.Core.Hardware;
using ThinkFan.Core.Simulation;
using Xunit;

namespace ThinkFan.Core.Tests;

/// <summary>
/// Fan-model tests over the byte-level fake: register map, the select-then-write dance, RPM
/// decoding, sensor filtering and write-verify behaviour.
/// </summary>
public class ThinkPadFanTests
{
    [Fact]
    public void Snapshot_reads_control_rpm_and_all_twelve_sensors()
    {
        var (fan, _, _) = TestRig.CreateFakeFan();

        var snapshot = fan.ReadSnapshot();

        Assert.True(snapshot.BiosOwnsFan);
        Assert.Equal(0x80, snapshot.Control.Raw);
        Assert.Equal(12, snapshot.Temperatures.Count);
        Assert.Equal(EcRegisters.Temp0, snapshot.Temperatures[0].Register);
        Assert.Equal(EcRegisters.TempExtended0, snapshot.Temperatures[8].Register);
        Assert.NotNull(snapshot.MaxTemperature);
    }

    [Fact]
    public void Absent_sensors_are_reported_as_null_not_zero()
    {
        var (fan, _, _) = TestRig.CreateFakeFan();

        var snapshot = fan.ReadSnapshot();
        var absent = snapshot.Temperatures.Where(t => t.Register is 0x7D or 0x7E or 0x7F or 0xC1 or 0xC2 or 0xC3);

        Assert.All(absent, sensor => Assert.Null(sensor.Celsius));
        Assert.DoesNotContain(snapshot.Temperatures, t => t.Celsius == 0);
    }

    [Fact]
    public void Max_temperature_ignores_absent_sensors()
    {
        var (fan, _, _) = TestRig.CreateFakeFan();

        var snapshot = fan.ReadSnapshot();

        // The CPU sensor is the hottest valid one in the simulator; 0x80 sentinels must not win.
        Assert.Equal(snapshot.CpuTemperature, snapshot.MaxTemperature);
        Assert.InRange(snapshot.MaxTemperature!.Value, 30, 40);
    }

    [Fact]
    public void Setting_a_level_selects_fan1_then_writes_the_control_byte()
    {
        var (fan, transport, ecu) = TestRig.CreateFakeFan();

        // Start with the shared RPM word pointed at "fan 2" so the model must switch back.
        ecu.Write(EcRegisters.FanSelect, EcRegisters.FanSelectFan2);

        Assert.True(fan.TrySetControl(FanLevel.Level4));

        Assert.Equal(0x04, ecu.Read(EcRegisters.FanControl));
        Assert.Equal(EcRegisters.FanSelectFan1, ecu.Read(EcRegisters.FanSelect));

        // Fan select must be written before the control byte (TPFC fanstuff.cpp:433-434).
        var fanControlIndex = transport.WriteLog.FindIndex(w => w.Register == EcRegisters.FanControl);
        var selectIndex = transport.WriteLog.FindIndex(w => w.Register == EcRegisters.FanSelect);
        Assert.True(selectIndex >= 0 && selectIndex < fanControlIndex,
            $"select at {selectIndex} should precede control at {fanControlIndex}");
    }

    [Fact]
    public void HandToBios_writes_0x80()
    {
        var (fan, _, ecu) = TestRig.CreateFakeFan();
        fan.SetControl(FanLevel.Level5);

        Assert.True(fan.HandToBios());
        Assert.Equal(0x80, ecu.Read(EcRegisters.FanControl));
        Assert.True(fan.IsBiosControlled());
    }

    [Fact]
    public void Rpm_word_is_assembled_high_times_256_plus_low()
    {
        // No DTT override here: the level under test must stay in place for the whole spin-up.
        var (fan, _, ecu) = TestRig.CreateFakeFan(new SimulatedEcOptions { DttOverrideInterval = null });

        fan.SetControl(FanLevel.Level6);
        for (var i = 0; i < 400; i++) ecu.Advance(TimeSpan.FromMilliseconds(50));

        var lo = ecu.Read(EcRegisters.FanRpmLow);
        var hi = ecu.Read(EcRegisters.FanRpmHigh);

        Assert.Equal((hi << 8) | lo, fan.ReadRpm());
        Assert.InRange(fan.ReadRpm(), 4000, 4600);
    }

    [Fact]
    public void Implausible_rpm_is_reported_as_minus_one()
    {
        var ec = new BrokenRpmEc();
        using var transport = new FakeEcTransport(new SimulatedEc(), TestRig.FastOptions());
        transport.Open();

        using var fan = new ThinkPadFan(ec, TestRig.FastFanOptions());

        // 0xFFFF is above TPFC's 0x1FFF plausibility ceiling (fanstuff.cpp:130-131).
        Assert.Equal(-1, fan.ReadRpm());
        Assert.Equal(-1, fan.ReadSnapshot().FanRpm);
    }

    [Fact]
    public void Fan_select_is_not_rewritten_when_already_on_fan1()
    {
        var (fan, transport, _) = TestRig.CreateFakeFan();

        fan.TrySetControl(FanLevel.Level2);
        var selectsAfterFirst = transport.WriteLog.Count(w => w.Register == EcRegisters.FanSelect);

        fan.TrySetControl(FanLevel.Level3);
        var selectsAfterSecond = transport.WriteLog.Count(w => w.Register == EcRegisters.FanSelect);

        // The simulator starts with fan 1 selected, so the select register is never touched.
        Assert.Equal(0, selectsAfterFirst);
        Assert.Equal(0, selectsAfterSecond);
    }

    [Fact]
    public void Write_rejected_by_the_ec_raises_when_verification_is_required()
    {
        var ec = new RevertingEc(0x80);
        using var transport = new FakeEcTransport(new SimulatedEc(), TestRig.FastOptions());
        transport.Open();
        using var fan = new ThinkPadFan(ec, TestRig.FastFanOptions(writeAttempts: 3));

        var ex = Assert.Throws<EcTransportException>(() => fan.SetControl(FanLevel.Level3));

        Assert.Equal(EcRegisters.FanControl, ex.Register);
        Assert.Equal("write-verify", ex.Step);
        Assert.Equal(1, fan.ConsecutiveWriteFailures);

        // TrySetControl reports the same failure without throwing.
        Assert.False(fan.TrySetControl(FanLevel.Level3));
        Assert.Equal(2, fan.ConsecutiveWriteFailures);
    }

    [Fact]
    public void Write_verify_retries_until_the_ec_accepts()
    {
        // Fails the first read-back, accepts afterwards: retry must recover on attempt 2.
        var ec = new FlakyAcceptEc(failFirstReadBacks: 1);
        using var fan = new ThinkPadFan(ec, TestRig.FastFanOptions(writeAttempts: 3));

        Assert.True(fan.TrySetControl(FanLevel.Level3));
        Assert.Equal(2, ec.ControlWrites);
        Assert.Equal(0, fan.ConsecutiveWriteFailures);
    }

    [Fact]
    public void Full_speed_level_requires_opt_in()
    {
        var (fan, _, _) = TestRig.CreateFakeFan();

        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => fan.TrySetControl(FanLevel.FullSpeed));
        Assert.Contains("damaging", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Single_fan_mode_never_writes_the_second_fan_leg()
    {
        var (fan, transport, _) = TestRig.CreateFakeFan();

        fan.TrySetControl(FanLevel.Level3);

        // Exactly one 0x2F write per attempt: no mirrored fan-2 write, no restore-select write.
        Assert.Equal(1, transport.WriteLog.Count(w => w.Register == EcRegisters.FanControl));
        Assert.DoesNotContain(transport.WriteLog,
            w => w.Register == EcRegisters.FanSelect && w.Value == EcRegisters.FanSelectFan2);
    }

    [Fact]
    public void Transport_errors_propagate_instead_of_being_swallowed()
    {
        var (fan, transport, _) = TestRig.CreateFakeFan();
        transport.FailAllReads = true;

        var ex = Assert.Throws<EcTransportException>(() => fan.ReadSnapshot());
        Assert.Contains("Injected", ex.Message);
    }

    [Fact]
    public void Write_transport_errors_propagate()
    {
        var (fan, transport, _) = TestRig.CreateFakeFan();
        transport.FailAllWrites = true;

        Assert.Throws<EcTransportException>(() => fan.SetControl(FanLevel.Level1));
    }

    [Fact]
    public void Extended_sensor_reads_can_be_skipped()
    {
        var ecu = new SimulatedEc();
        var transport = new FakeEcTransport(ecu, TestRig.FastOptions());
        transport.Open();

        var options = new ThinkPadFanOptions
        {
            Sleep = _ => { },
            ReadExtendedSensors = false,
        };

        using var fan = new ThinkPadFan(transport, options);

        Assert.Equal(EcRegisters.MainSensorCount, fan.ReadSnapshot().Temperatures.Count);
    }

    /// <summary>EC that never retains a fan-control write, to drive the retry/verify path.</summary>
    private sealed class RevertingEc : IEcTransport
    {
        private readonly byte _stickyControl;

        public RevertingEc(byte stickyControl) => _stickyControl = stickyControl;

        public string Name => "RevertingEc";

        public bool IsOpen => true;

        public void Open() { }

        public byte ReadByte(byte register) => register == EcRegisters.FanControl ? _stickyControl : (byte)0;

        public void WriteByte(byte register, byte value) { }

        public void Dispose() { }
    }

    /// <summary>Accepts the write but reports the previous value for the first N read-backs.</summary>
    private sealed class FlakyAcceptEc : IEcTransport
    {
        private int _readBacksToFail;
        private byte _control = 0x80;

        public FlakyAcceptEc(int failFirstReadBacks) => _readBacksToFail = failFirstReadBacks;

        public string Name => "FlakyAcceptEc";

        public bool IsOpen => true;

        public int ControlWrites { get; private set; }

        public void Open() { }

        public byte ReadByte(byte register)
        {
            if (register != EcRegisters.FanControl) return 0;

            if (_readBacksToFail > 0)
            {
                _readBacksToFail--;
                return 0x80;      // stale value: verification fails, caller retries
            }

            return _control;
        }

        public void WriteByte(byte register, byte value)
        {
            if (register != EcRegisters.FanControl) return;
            ControlWrites++;
            _control = value;
        }

        public void Dispose() { }
    }

    /// <summary>Reports an implausible RPM word.</summary>
    private sealed class BrokenRpmEc : IEcTransport
    {
        public string Name => "BrokenRpmEc";

        public bool IsOpen => true;

        public void Open() { }

        public byte ReadByte(byte register) => register switch
        {
            EcRegisters.FanRpmLow => 0xFF,
            EcRegisters.FanRpmHigh => 0xFF,
            _ => 0x00,
        };

        public void WriteByte(byte register, byte value) { }

        public void Dispose() { }
    }
}
