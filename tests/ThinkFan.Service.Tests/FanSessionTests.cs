using ThinkFan.Core.Ec;
using ThinkFan.Core.Simulation;
using ThinkFan.Ipc;
using ThinkFan.Service;
using Xunit;

namespace ThinkFan.Service.Tests;

public sealed class FanSessionTests
{
    [Theory]
    [InlineData("21M7CTO1WW", "R2JET48W(1.25 )", true)]
    [InlineData("21M7CTO1WW", "R2JET48W(1.25)", true)]
    [InlineData("21M7", "R2JET48W(1.25 )", false)]
    [InlineData("21M7CTO1WW", "R2JET49W(1.26 )", false)]
    [InlineData(null, null, false)]
    public void Only_exact_verified_target_is_admitted(string? model, string? bios, bool matches)
    {
        if (matches) TargetIdentity.RequireMatch(model, bios);
        else Assert.Throws<InvalidOperationException>(() => TargetIdentity.RequireMatch(model, bios));
    }

    [Fact]
    public void Read_only_never_writes_even_with_selector_external_ownership_and_fault()
    {
        using var rig = new Rig(false);
        rig.Ecu.Write(EcRegisters.FanSelect, 1);
        rig.Ecu.OverrideFanControl(5);
        rig.Session.Maintain();
        Assert.True(rig.Session.Status().TelemetryValid);
        Assert.Equal("external", rig.Session.Status().FanController);
        Assert.IsType<ErrorMessage>(rig.Send(new SetModeMessage(FanMode.Bios)));
        Assert.IsType<ErrorMessage>(rig.Send(new SetModeMessage(FanMode.Smart)));
        Assert.IsType<ErrorMessage>(rig.Send(new SetLevelMessage(5)));
        Assert.IsType<ErrorMessage>(rig.Send(new SetProfileMessage("silent")));
        rig.Transport.FailAllReads = true;
        rig.Session.Maintain();
        rig.Session.Disconnect();
        rig.Session.Shutdown();
        Assert.Empty(rig.Transport.WriteLog);
        Assert.Throws<InvalidOperationException>(() => rig.Fan.Transport.WriteByte(EcRegisters.FanControl, 0x80));
    }

    [Theory]
    [InlineData(-1)] [InlineData(8)] [InlineData(9)] [InlineData(63)] [InlineData(65)] [InlineData(128)] [InlineData(255)]
    public void Does_not_accept_unproven_or_special_levels(int level)
    {
        using var rig = new Rig();
        Assert.IsType<ErrorMessage>(rig.Send(new SetLevelMessage(level)));
        Assert.Empty(rig.Transport.WriteLog);
        Assert.Throws<InvalidOperationException>(() => rig.Fan.Transport.WriteByte(EcRegisters.FanSelect, 0));
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)]
    [InlineData(5)] [InlineData(6)] [InlineData(7)] [InlineData(0x40)]
    public void Accepts_all_valid_levels_including_zero_and_disengaged(int level)
    {
        using var rig = new Rig();
        Assert.IsType<AckMessage>(rig.Send(new SetLevelMessage(level)));
        Assert.Equal("manual", rig.Session.Status().Mode);
        Assert.Equal(level, rig.Session.Status().FanLevel);
        Assert.Equal((byte)level, rig.Ecu.Read(EcRegisters.FanControl));
    }

    [Fact]
    public void Requires_CPU_and_RPM_even_when_other_sensors_are_valid_then_recovers_to_BIOS()
    {
        using var rig = new Rig();
        rig.Ecu.Write(EcRegisters.Temp0, 0x80);
        Assert.IsType<ErrorMessage>(rig.Send(new SetLevelMessage(2)));
        Assert.Null(rig.Session.Status().CpuC);
        Assert.Empty(rig.Transport.WriteLog);
        rig.Ecu.Write(EcRegisters.Temp0, 44);
        Assert.IsType<AckMessage>(rig.Send(new SetLevelMessage(2)));
        rig.Ecu.Write(EcRegisters.Temp0, 0);
        rig.Session.Maintain();
        Assert.False(rig.Session.Status().TelemetryValid);
        Assert.Equal("bios", rig.Session.Status().FanController);
        Assert.Equal<byte>([2, 0x80], rig.Transport.WriteLog.Select(w => w.Value));
    }

    [Fact]
    public void Manual_level_holds_selected_level_and_hands_back_at_critical_BIOS()
    {
        using var rig = new Rig();
        Assert.IsType<AckMessage>(rig.Send(new SetLevelMessage(2)));
        rig.Ecu.Write(EcRegisters.Temp0, 67);
        rig.Session.Maintain();
        Assert.Equal(2, rig.Session.Status().FanLevel);
        Assert.IsType<AckMessage>(rig.Send(new SetLevelMessage(0x40)));
        Assert.Equal(0x40, rig.Session.Status().FanLevel);
        rig.Ecu.Write(EcRegisters.Temp0, 85);
        rig.Session.Maintain();
        Assert.Equal("thinkfan", rig.Session.Status().FanController);
        rig.Ecu.Write(EcRegisters.Temp0, 95);
        rig.Session.Maintain();
        Assert.Equal("thinkfan", rig.Session.Status().FanController);
        rig.Ecu.Write(EcRegisters.Temp0, 100);
        rig.Session.Maintain();
        Assert.Equal("thinkfan", rig.Session.Status().FanController);
        rig.Ecu.Write(EcRegisters.Temp0, 104);
        rig.Session.Maintain();
        Assert.Equal("thinkfan", rig.Session.Status().FanController);
        rig.Ecu.Write(EcRegisters.Temp0, 105);
        rig.Session.Maintain();
        Assert.Equal("bios", rig.Session.Status().FanController);
        Assert.Equal<byte>([2, 0x40, 0x80], rig.Transport.WriteLog.Select(w => w.Value));
    }

    [Fact]
    public void Manual_level_zero_allows_zero_rpm_without_stall_fault()
    {
        using var rig = new Rig();
        Assert.IsType<AckMessage>(rig.Send(new SetLevelMessage(0)));
        for (var i = 0; i < 4; i++)
        {
            rig.Now += TimeSpan.FromSeconds(2);
            Assert.IsType<AckMessage>(rig.Send(new HeartbeatMessage(0)));
            rig.Session.Maintain();
        }
        Assert.Equal("manual", rig.Session.Status().Mode);
        Assert.Equal("thinkfan", rig.Session.Status().FanController);
        Assert.Equal(0, rig.Session.Status().FanLevel);
        Assert.Null(rig.Session.Status().Notice);
    }

    [Fact]
    public void Smart_curve_translates_percent_points_across_ec_levels_with_hysteresis()
    {
        using var rig = new Rig();
        var curve = new FanCurveDto(
        [
            new(35, 0),
            new(50, 38),   // L3
            new(65, 75),   // L6
            new(75, 100),  // Disengaged (0x40)
        ], HysteresisC: 3);

        Assert.IsType<AckMessage>(rig.Send(new SetCurveMessage("balanced", curve)));
        Assert.IsType<AckMessage>(rig.Send(new SetModeMessage(FanMode.Smart)));

        rig.Ecu.Write(EcRegisters.Temp0, 34);
        rig.Session.Maintain();
        Assert.Equal(0, rig.Session.Status().FanLevel);

        rig.Ecu.Write(EcRegisters.Temp0, 50);
        rig.Session.Maintain();
        Assert.Equal(3, rig.Session.Status().FanLevel);

        rig.Ecu.Write(EcRegisters.Temp0, 65);
        rig.Session.Maintain();
        Assert.Equal(6, rig.Session.Status().FanLevel);

        rig.Ecu.Write(EcRegisters.Temp0, 75);
        rig.Session.Maintain();
        Assert.Equal(0x40, rig.Session.Status().FanLevel);
    }

    [Fact]
    public void Low_RPM_after_spin_up_exits_even_with_heartbeat()
    {
        using var rig = new Rig();
        Assert.IsType<AckMessage>(rig.Send(new SetLevelMessage(5)));
        rig.Session.Maintain();
        rig.Now += TimeSpan.FromSeconds(4);
        Assert.IsType<AckMessage>(rig.Send(new HeartbeatMessage(0)));
        rig.Session.Maintain();
        Assert.Equal("manual", rig.Session.Status().Mode);
        rig.Now += TimeSpan.FromSeconds(2);
        rig.Session.Maintain();
        Assert.Equal("bios", rig.Session.Status().FanController);
        Assert.Contains("RPM", rig.Session.Status().Notice);
        Assert.Equal<byte>([5, 0x80], rig.Transport.WriteLog.Select(w => w.Value));
    }

    [Fact]
    public void Conflict_before_and_while_active_is_visible_and_never_reasserts()
    {
        using var rig = new Rig();
        rig.Conflict = "TPFanControl running";
        Assert.IsType<ErrorMessage>(rig.Send(new SetLevelMessage(5)));
        Assert.Empty(rig.Transport.WriteLog);
        rig.Conflict = null;
        Assert.IsType<AckMessage>(rig.Send(new SetLevelMessage(2)));
        rig.Conflict = "TPFanControl restarted";
        rig.Ecu.OverrideFanControl(7);
        rig.Session.Maintain();
        rig.Session.Disconnect();
        Assert.Equal("external", rig.Session.Status().FanController);
        Assert.Contains("TPFanControl", rig.Session.Status().Notice);
        Assert.Equal<byte>([2], rig.Transport.WriteLog.Select(w => w.Value));
    }

    [Fact]
    public void Firmware_steal_is_not_treated_as_a_successful_reassertion()
    {
        using var rig = new Rig();
        Assert.IsType<AckMessage>(rig.Send(new SetLevelMessage(5)));
        rig.Ecu.OverrideFanControl(0x80);
        rig.Session.Maintain();
        Assert.Equal("bios", rig.Session.Status().Mode);
        Assert.Single(rig.Transport.WriteLog);
        Assert.Contains("changed", rig.Session.Status().Notice);
    }

    [Fact]
    public void Failed_hand_back_is_visible_and_blocks_reacquire_until_verified()
    {
        using var rig = new Rig();
        Assert.IsType<AckMessage>(rig.Send(new SetLevelMessage(2)));
        rig.Transport.FailNextWrites(1);
        Assert.IsType<ErrorMessage>(rig.Send(new SetModeMessage(FanMode.Bios)));
        Assert.Equal("unconfirmed", rig.Session.Status().FanController);
        Assert.IsType<ErrorMessage>(rig.Send(new SetLevelMessage(5)));
        rig.Session.Maintain();
        Assert.Equal("bios", rig.Session.Status().FanController);
        Assert.Contains(rig.Events, e => e.Contains("verified (0x80)"));
        Assert.Equal<byte>([2, 0x80], rig.Transport.WriteLog.Select(w => w.Value));
    }

    [Fact]
    public void Selecting_profile_in_manual_or_bios_does_not_change_mode_or_hand_back()
    {
        using var rig = new Rig();
        rig.Session.Maintain();

        // In BIOS mode, selecting a profile updates the stored profile without taking control.
        Assert.IsType<AckMessage>(rig.Send(new SetProfileMessage("silent")));
        Assert.Equal("bios", rig.Session.Status().Mode);
        Assert.Equal("silent", rig.Session.Status().Profile);
        Assert.Equal("bios", rig.Session.Status().FanController);
        Assert.Empty(rig.Transport.WriteLog);

        // In Manual level 2 and level 5, selecting any built-in profile keeps Manual ownership.
        foreach (var level in new[] { 2, 5 })
        {
            Assert.IsType<AckMessage>(rig.Send(new SetLevelMessage(level)));
            foreach (var profile in new[] { "silent", "balanced", "performance" })
            {
                Assert.IsType<AckMessage>(rig.Send(new SetProfileMessage(profile)));
                var status = rig.Session.Status();
                Assert.Equal("manual", status.Mode);
                Assert.Equal("thinkfan", status.FanController);
                Assert.Equal(level, status.FanLevel);
                Assert.Equal(profile, status.Profile);
                Assert.Null(status.Notice);
                Assert.NotEqual(0x80, rig.Ecu.Read(EcRegisters.FanControl));
            }
        }
    }

    [Fact]
    public void Heartbeat_after_expiry_does_not_restore_previous_mode()
    {
        using var rig = new Rig();
        Assert.IsType<AckMessage>(rig.Send(new SetLevelMessage(5)));
        rig.Now += TimeSpan.FromSeconds(11);
        Assert.IsType<AckMessage>(rig.Send(new HeartbeatMessage(0)));
        rig.Session.Maintain();
        Assert.Equal("bios", rig.Session.Status().FanController);
        Assert.Contains(rig.Events, e => e.Contains("Heartbeat expired"));
        Assert.Equal<byte>([5, 0x80], rig.Transport.WriteLog.Select(w => w.Value));
    }

    [Fact]
    public void Transient_ec_timeouts_below_threshold_do_not_drop_control_and_consecutive_timeouts_hand_back_to_bios()
    {
        var ecu = new SimulatedEc(new SimulatedEcOptions { DttOverrideInterval = null });
        using var inner = new FakeEcTransport(ecu);
        using var transport = new TimeoutInjectingEcTransport(inner);
        using var fan = ReleaseEcTransport.CreateFan(transport, true);
        var now = TimeSpan.Zero;
        var events = new List<string>();
        var session = new FanSession(fan, new ServiceOptions(true), () => null, events.Add, () => now);
        session.Connect();
        Assert.IsType<StatusMessage>(session.Handle(new HelloMessage("test")));
        Assert.IsType<AckMessage>(session.Handle(new HeartbeatMessage(0)));
        Assert.IsType<AckMessage>(session.Handle(new SetLevelMessage(4)));

        // Two consecutive timeouts (< MaxConsecutiveReadFailures = 3) keep manual/thinkfan control.
        transport.FailNextReadsWithTimeout = 2;
        session.Maintain();
        Assert.Equal("manual", session.Status().Mode);
        Assert.Equal("thinkfan", session.Status().FanController);
        session.Maintain();
        Assert.Equal("manual", session.Status().Mode);
        Assert.Equal("thinkfan", session.Status().FanController);

        // A successful read resets the consecutive-failure counter.
        session.Maintain();
        Assert.Equal("manual", session.Status().Mode);
        Assert.Equal("thinkfan", session.Status().FanController);

        // Three consecutive timeouts reach MaxConsecutiveReadFailures and hand back to BIOS.
        transport.FailNextReadsWithTimeout = 3;
        session.Maintain();
        Assert.Equal("manual", session.Status().Mode);
        session.Maintain();
        Assert.Equal("manual", session.Status().Mode);
        session.Maintain();
        Assert.Equal("bios", session.Status().Mode);
        Assert.Equal("bios", session.Status().FanController);
        Assert.Equal(0x80, ecu.Read(EcRegisters.FanControl));
    }

    private sealed class TimeoutInjectingEcTransport(FakeEcTransport inner) : IExclusiveEcTransport
    {
        public int FailNextReadsWithTimeout { get; set; }
        public string Name => inner.Name;
        public bool IsOpen => inner.IsOpen;
        public void Open() => inner.Open();
        public T RunExclusive<T>(Func<T> operation) => operation();
        public void WriteByte(byte register, byte value) => inner.WriteByte(register, value);
        public byte ReadByte(byte register)
        {
            if (FailNextReadsWithTimeout > 0)
            {
                FailNextReadsWithTimeout--;
                throw new EcTimeoutException("Injected EC timeout.", register, "read:command", TimeSpan.FromMilliseconds(250));
            }

            return inner.ReadByte(register);
        }
        public void Dispose() => inner.Dispose();
    }

    private sealed class Rig : IDisposable
    {
        public SimulatedEc Ecu { get; } = new(new SimulatedEcOptions { DttOverrideInterval = null });
        public FakeEcTransport Transport { get; }
        public ThinkFan.Core.Hardware.ThinkPadFan Fan { get; }
        public FanSession Session { get; }
        public TimeSpan Now;
        public List<string> Events { get; } = [];
        public string? Conflict;
        public Rig(bool writes = true)
        {
            Transport = new FakeEcTransport(Ecu);
            Fan = ReleaseEcTransport.CreateFan(Transport, writes);
            Session = new FanSession(Fan, new ServiceOptions(writes), () => Conflict, Events.Add, () => Now);
            Session.Connect();
            Assert.IsType<StatusMessage>(Send(new HelloMessage("test")));
            Assert.IsType<AckMessage>(Send(new HeartbeatMessage(0)));
        }
        public IpcMessage Send(IpcMessage request) => Session.Handle(request);
        public void Dispose() => Fan.Dispose();
    }
}
