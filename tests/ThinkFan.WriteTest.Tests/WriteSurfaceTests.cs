using ThinkFan.Core.Ec;
using ThinkFan.Core.Simulation;
using Xunit;

namespace ThinkFan.WriteTest.Tests;

/// <summary>
/// The write surface: whatever the run does, 0x2F only ever sees 0x02, 0x05 and 0x80, level 64 is
/// never written, and no register other than the fan control/selector is touched.
/// </summary>
public sealed class WriteSurfaceTests
{
    [Fact]
    public void A_complete_run_only_writes_the_two_levels_and_the_bios_hand_back()
    {
        var rig = new WriteTestRig();

        var report = rig.Run();

        Assert.True(report.PreflightPassed);
        Assert.All(rig.FanControlWrites, value =>
            Assert.Contains(value, new byte[] { FanLevel.Level2.Raw, FanLevel.Level5.Raw, FanLevel.BiosAuto.Raw }));
        Assert.Contains(FanLevel.Level2.Raw, rig.FanControlWrites);
        Assert.Contains(FanLevel.Level5.Raw, rig.FanControlWrites);
        Assert.Contains(FanLevel.BiosAuto.Raw, rig.FanControlWrites);
    }

    [Fact]
    public void Level_64_is_never_written()
    {
        var rig = new WriteTestRig();

        _ = rig.Run();

        Assert.DoesNotContain(FanLevel.FullSpeed.Raw, rig.FanControlWrites);
        Assert.DoesNotContain((byte)0x40, rig.FanControlWrites);
        Assert.All(rig.Transport.WriteLog, w =>
            Assert.False(w.Register == EcRegisters.FanControl && w.Value == 0x40));
    }

    [Fact]
    public void No_register_other_than_fan_control_and_fan_select_is_written()
    {
        var rig = new WriteTestRig();

        _ = rig.Run();

        Assert.All(rig.Transport.WriteLog, w =>
            Assert.Contains(w.Register, new byte[] { EcRegisters.FanControl, EcRegisters.FanSelect }));
    }

    [Fact]
    public void Fan_select_only_ever_gets_a_valid_selector_value()
    {
        var rig = new WriteTestRig();

        _ = rig.Run();

        Assert.All(rig.Transport.WriteLog.Where(w => w.Register == EcRegisters.FanSelect), w =>
            Assert.Contains(w.Value, new byte[] { EcRegisters.FanSelectFan1, EcRegisters.FanSelectFan2 }));
    }

    [Fact]
    public void The_guard_refuses_any_other_fan_control_value()
    {
        var inner = new FakeEcTransport();
        var guard = new FanWriteGuard(inner);

        Assert.Throws<InvalidOperationException>(() => guard.WriteByte(EcRegisters.FanControl, 0x40));
        Assert.Throws<InvalidOperationException>(() => guard.WriteByte(EcRegisters.FanControl, 0x07));
        Assert.Throws<InvalidOperationException>(() => guard.WriteByte(EcRegisters.FanControl, 0x00));

        Assert.Empty(inner.WriteLog);

        // The three permitted values pass through untouched.
        guard.WriteByte(EcRegisters.FanControl, FanLevel.Level2.Raw);
        guard.WriteByte(EcRegisters.FanControl, FanLevel.Level5.Raw);
        guard.WriteByte(EcRegisters.FanControl, FanLevel.BiosAuto.Raw);

        Assert.Equal(
            new byte[] { FanLevel.Level2.Raw, FanLevel.Level5.Raw, FanLevel.BiosAuto.Raw },
            inner.WriteLog.Select(w => w.Value));
    }

    [Fact]
    public void The_guard_passes_other_registers_through()
    {
        var inner = new FakeEcTransport();
        var guard = new FanWriteGuard(inner);

        guard.WriteByte(EcRegisters.FanSelect, EcRegisters.FanSelectFan1);

        Assert.Single(inner.WriteLog);
        Assert.Equal(EcRegisters.FanSelect, inner.WriteLog[0].Register);
    }

    [Fact]
    public void Single_fan_is_the_default_and_both_fans_mirrors_the_write_to_fan_2()
    {
        var singleReport = new WriteTestRig().Run();
        Assert.True(singleReport.SingleFan);

        var bothRig = new WriteTestRig(configure: o => o with
        {
            FanOptions = new Core.Hardware.ThinkPadFanOptions
            {
                SingleFan = false,
                Sleep = _ => { },
                SelectSettleDelay = TimeSpan.Zero,
                WriteRetryDelay = TimeSpan.Zero,
                WriteAttempts = 3,
            },
        });
        var bothReport = bothRig.Run();

        Assert.False(bothReport.SingleFan);
        Assert.Contains(bothRig.Transport.WriteLog, w =>
            w.Register == EcRegisters.FanSelect && w.Value == EcRegisters.FanSelectFan2);
        Assert.All(bothRig.FanControlWrites, value =>
            Assert.Contains(value, new byte[] { FanLevel.Level2.Raw, FanLevel.Level5.Raw, FanLevel.BiosAuto.Raw }));
    }
}
