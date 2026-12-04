using Xunit;
using ThinkFan.Core.Ec;
using ThinkFan.Core.Simulation;
using ThinkFan.Probe;

namespace ThinkFan.Probe.Tests;

public sealed class EcWriteVerifierTests
{
    private static EcWriteVerifier CreateVerifier(IEcTransport transport, SimulatedEc ecu, bool allowDualFan = true) =>
        new(
            transport,
            allowDualFanCheck: allowDualFan,
            holdDuration: TimeSpan.FromMilliseconds(2),
            pollInterval: TimeSpan.FromMilliseconds(1),
            biosSettleDuration: TimeSpan.FromMilliseconds(1),
            fanSelectSettle: TimeSpan.Zero,
            delay: _ => { ecu.Advance(TimeSpan.FromSeconds(1)); return Task.CompletedTask; });

    [Fact]
    public void Write_guard_allows_only_levels_2_5_0x80_and_optional_fan_select()
    {
        var fake = new FakeEcTransport();
        fake.Open();
        var guard = new ProbeWriteEcTransport(fake, allowFanSelect: true);

        guard.WriteByte(0x2F, 2);
        guard.WriteByte(0x2F, 5);
        guard.WriteByte(0x2F, 0x80);
        guard.WriteByte(0x31, 0x01);
        guard.WriteByte(0x31, 0x00);

        Assert.Throws<InvalidOperationException>(() => guard.WriteByte(0x2F, 0));
        Assert.Throws<InvalidOperationException>(() => guard.WriteByte(0x2F, 0x40));
        Assert.Throws<InvalidOperationException>(() => guard.WriteByte(0x2F, 3));
        Assert.Throws<InvalidOperationException>(() => guard.WriteByte(0x31, 0x02));
        Assert.Throws<InvalidOperationException>(() => guard.WriteByte(0x78, 0x00));

        var noSelectGuard = new ProbeWriteEcTransport(fake, allowFanSelect: false);
        Assert.Throws<InvalidOperationException>(() => noSelectGuard.WriteByte(0x31, 0x01));
    }

    [Fact]
    public async Task Happy_path_tests_level_2_5_restores_0x80_and_checks_dual_fan()
    {
        var ecu = new SimulatedEc(new SimulatedEcOptions
        {
            DttOverrideInterval = null,
            IdleTemperatureC = 42,
            InitialFanControl = 0x80,
        });
        var fake = new FakeEcTransport(ecu);

        var result = await CreateVerifier(fake, ecu).RunAsync();

        Assert.Null(result.AbortedReason);
        Assert.True(result.BiosHandbackVerified);
        Assert.True(result.RpmResponded);
        Assert.Equal(3, result.Steps.Count);
        Assert.Equal("0x02", result.Steps[0].ReadBackHex);
        Assert.Equal("0x05", result.Steps[1].ReadBackHex);
        Assert.Equal("0x80", result.Steps[2].ReadBackHex);
        Assert.NotNull(result.DualFanCheck);
        Assert.Equal((byte)0x80, fake.ReadByte(EcRegisters.FanControl));
        Assert.Equal((byte)0x00, fake.ReadByte(EcRegisters.FanSelect));
    }

    [Fact]
    public async Task Preflight_aborts_without_writes_when_not_bios_or_too_hot_or_competing_tool()
    {
        var ecu1 = new SimulatedEc(new SimulatedEcOptions { DttOverrideInterval = null, IdleTemperatureC = 40, InitialFanControl = 3 });
        var nonBios = new FakeEcTransport(ecu1);
        var r1 = await CreateVerifier(nonBios, ecu1).RunAsync();
        Assert.NotNull(r1.AbortedReason);
        Assert.Empty(nonBios.WriteLog);

        var ecu2 = new SimulatedEc(new SimulatedEcOptions { DttOverrideInterval = null, IdleTemperatureC = 76, InitialFanControl = 0x80 });
        var hot = new FakeEcTransport(ecu2);
        var r2 = await CreateVerifier(hot, ecu2).RunAsync();
        Assert.NotNull(r2.AbortedReason);
        Assert.Empty(hot.WriteLog);

        var ecu3 = new SimulatedEc(new SimulatedEcOptions { DttOverrideInterval = null, IdleTemperatureC = 40, InitialFanControl = 0x80 });
        var competing = new FakeEcTransport(ecu3);
        var r3 = await CreateVerifier(competing, ecu3).RunAsync(new[] { "TPFanControl" });
        Assert.NotNull(r3.AbortedReason);
        Assert.Empty(competing.WriteLog);
    }

    [Fact]
    public async Task Mid_test_high_temp_aborts_and_restores_0x80()
    {
        var ecu = new SimulatedEc(new SimulatedEcOptions { DttOverrideInterval = null, IdleTemperatureC = 45, InitialFanControl = 0x80 });
        var overheated = new OverheatOnWriteTransport(new FakeEcTransport(ecu), ecu);

        var result = await CreateVerifier(overheated, ecu).RunAsync();

        Assert.NotNull(result.AbortedReason);
        Assert.True(result.BiosHandbackVerified);
        Assert.Equal((byte)0x80, ecu.Read(EcRegisters.FanControl));
    }

    private sealed class OverheatOnWriteTransport(FakeEcTransport inner, SimulatedEc ecu) : IEcTransport
    {
        public string Name => inner.Name;
        public bool IsOpen => inner.IsOpen;
        public void Open() => inner.Open();
        public byte ReadByte(byte register) => inner.ReadByte(register);
        public void WriteByte(byte register, byte value)
        {
            inner.WriteByte(register, value);
            if (register == EcRegisters.FanControl && value == 2)
                ecu.Write(0x78, 82);
        }
        public void Dispose() => inner.Dispose();
    }
}
