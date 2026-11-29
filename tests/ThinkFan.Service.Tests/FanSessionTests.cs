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
    [InlineData(0)] [InlineData(1)] [InlineData(3)] [InlineData(4)] [InlineData(6)] [InlineData(7)]
    [InlineData(64)] [InlineData(128)] [InlineData(-1)]
    public void Does_not_accept_unproven_or_special_levels(int level)
    {
        using var rig = new Rig();
        Assert.IsType<ErrorMessage>(rig.Send(new SetLevelMessage(level)));
        Assert.Empty(rig.Transport.WriteLog);
        Assert.Throws<InvalidOperationException>(() => rig.Fan.Transport.WriteByte(EcRegisters.FanSelect, 0));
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
    public void One_shot_70C_rule_is_not_ported_manual_has_early_boost_and_critical_BIOS()
    {
        using var rig = new Rig();
        Assert.IsType<AckMessage>(rig.Send(new SetLevelMessage(2)));
        rig.Ecu.Write(EcRegisters.Temp0, 67);
        rig.Session.Maintain();
        Assert.Equal(5, rig.Session.Status().FanLevel);
        rig.Ecu.Write(EcRegisters.Temp0, 71);
        rig.Session.Maintain();
        Assert.Equal("manual", rig.Session.Status().Mode);
        rig.Ecu.Write(EcRegisters.Temp0, 85);
        rig.Session.Maintain();
        Assert.Equal("bios", rig.Session.Status().FanController);
        Assert.Equal<byte>([2, 5, 0x80], rig.Transport.WriteLog.Select(w => w.Value));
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
    public void Heartbeat_after_expiry_does_not_restore_previous_mode()
    {
        using var rig = new Rig();
        Assert.IsType<AckMessage>(rig.Send(new SetLevelMessage(5)));
        rig.Now += TimeSpan.FromSeconds(6);
        Assert.IsType<AckMessage>(rig.Send(new HeartbeatMessage(0)));
        rig.Session.Maintain();
        Assert.Equal("bios", rig.Session.Status().FanController);
        Assert.Contains(rig.Events, e => e.Contains("Heartbeat expired"));
        Assert.Equal<byte>([5, 0x80], rig.Transport.WriteLog.Select(w => w.Value));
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
