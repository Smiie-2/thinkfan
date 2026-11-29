using ThinkFan.Core.Control;
using ThinkFan.Core.Ec;
using ThinkFan.Core.Hardware;
using ThinkFan.Core.Profiles;
using ThinkFan.Core.Safety;
using ThinkFan.Core.Simulation;
using ThinkFan.Ipc;
using ThinkFan.Service;
using Xunit;

namespace ThinkFan.Service.Tests;

public sealed class FanSessionTests
{
    private static (FanSession Session, FakeEcTransport Transport, SimulatedEc Ecu, FanController Controller) Create(bool writes = false, TimeSpan? timeout = null)
    {
        var ecu = new SimulatedEc(new SimulatedEcOptions { DttOverrideInterval = null });
        var transport = new FakeEcTransport(ecu, new EcTransportOptions { UseEcMutex = false, Sleep = _ => { } });
        transport.Open();
        var fan = new ThinkPadFan(transport, new ThinkPadFanOptions { Sleep = _ => { }, WriteRetryDelay = TimeSpan.Zero, SelectSettleDelay = TimeSpan.Zero });
        var now = TimeSpan.Zero;
        var controller = new FanController(fan, ProfileLibrary.Balanced, new FanControllerOptions { SafetyOptions = new SafetyOptions { HeartbeatTimeout = timeout ?? TimeSpan.FromSeconds(5), WatchdogInterval = TimeSpan.FromMilliseconds(1), Clock = () => now } });
        var options = new ServiceOptions { EnableWrites = writes, HeartbeatTimeoutSeconds = 5 };
        return (new FanSession(fan, controller, options, () => now), transport, ecu, controller);
    }

    [Fact]
    public void ReadOnlyModeRejectsWritesWithoutWritingEc()
    {
        var (session, transport, _, _) = Create();
        var before = transport.Writes;
        Assert.IsType<ErrorMessage>(session.Handle(new SetModeMessage(ThinkFan.Ipc.FanMode.Manual)));
        Assert.IsType<ErrorMessage>(session.Handle(new SetLevelMessage(4)));
        Assert.Equal(before, transport.Writes);
    }

    [Fact]
    public void HeartbeatLossHandsControlToFirmware()
    {
        var (session, transport, ecu, controller) = Create(writes: true, timeout: TimeSpan.FromSeconds(-1));
        Assert.IsType<AckMessage>(session.Handle(new SetLevelMessage(4)));
        session.Maintain();
        Assert.Equal((byte)0x80, ecu.Read(EcRegisters.FanControl));
        Assert.Contains(controller.Safety.Events, e => e.Kind == "heartbeat-lost");
        Assert.Contains(transport.WriteLog, w => w.Value == 0x80);
    }

    [Fact]
    public void DisconnectHandsControlToFirmware()
    {
        var (session, _, ecu, _) = Create(writes: true);
        session.Handle(new SetLevelMessage(3));
        session.Disconnect();
        Assert.Equal((byte)0x80, ecu.Read(EcRegisters.FanControl));
    }

    [Fact]
    public void StatusReportsEcAndControllerState()
    {
        var (session, _, _, _) = Create();
        var status = session.Status();
        Assert.Equal("bios", status.Mode);
        Assert.Equal(0x80, status.FanLevel);
        Assert.True(status.Rpm >= 0);
        Assert.NotEmpty(status.Temps);
        Assert.Equal("bios", status.FanController);
    }
}
