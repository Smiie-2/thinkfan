using ThinkFan.Core.Ec;
using ThinkFan.Core.Simulation;
using Xunit;

namespace ThinkFan.Core.Tests;

/// <summary>
/// Protocol-level tests: the real <see cref="AcpiEcTransport"/> state machine against
/// <see cref="SimulatedPortIo"/>, so IBF/OBF handling, timeouts and layout fallback are exercised
/// rather than assumed.
/// </summary>
public class AcpiEcTransportTests
{
    [Fact]
    public void Open_probes_layout_and_reads_a_register()
    {
        var (transport, portIo, ecu) = TestRig.CreateProtocolTransport(EcPortLayout.Type2Classic);

        transport.Open();

        Assert.True(transport.IsOpen);
        Assert.Equal(EcPortLayout.Type2Classic, transport.CurrentLayout);
        Assert.Equal(0x80, transport.ReadByte(EcRegisters.FanControl));
        Assert.True(portIo.StatusPolls > 0);
        transport.Dispose();
    }

    [Fact]
    public void Write_then_read_round_trips()
    {
        var (transport, _, ecu) = TestRig.CreateProtocolTransport();

        transport.Open();
        transport.WriteByte(EcRegisters.FanControl, 0x04);

        Assert.Equal(0x04, ecu.Read(EcRegisters.FanControl));
        Assert.Equal(0x04, transport.ReadByte(EcRegisters.FanControl));
        Assert.Equal(1, ecu.WriteCounts[EcRegisters.FanControl]);
        transport.Dispose();
    }

    [Fact]
    public void Write_follows_the_acpi_command_sequence()
    {
        // The real protocol writes 0x81 to the control port, then address, then data to the data port.
        var (transport, portIo, ecu) = TestRig.CreateProtocolTransport();

        transport.Open();
        transport.WriteByte(0x2F, 0x05);

        // The simulated EC only stores the value if the whole handshake was performed.
        Assert.Equal(0x05, ecu.Read(0x2F));

        // 0x31 (fan select) is not written by the transport itself; the fan model does that.
        Assert.Equal(0, ecu.WriteCounts.GetValueOrDefault((byte)0x31));
        Assert.True(portIo.StatusPolls >= 4);
        transport.Dispose();
    }

    [Fact]
    public void Read_of_an_unwritten_register_returns_zero_not_ff()
    {
        var (transport, _, _) = TestRig.CreateProtocolTransport();
        transport.Open();

        Assert.Equal(0x00, transport.ReadByte(0x99));
        transport.Dispose();
    }

    [Fact]
    public void Stalled_input_buffer_times_out_and_throws()
    {
        var (transport, portIo, _) = TestRig.CreateProtocolTransport(
            options: TestRig.TimeoutOptions(TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(10)));

        transport.Open();
        portIo.StallInputBuffer = true;

        var ex = Assert.Throws<EcTimeoutException>(() => transport.ReadByte(EcRegisters.FanControl));
        Assert.Equal(EcRegisters.FanControl, ex.Register);
        Assert.True(ex.Step!.StartsWith("read", StringComparison.Ordinal), ex.Step);
        transport.Dispose();
    }

    [Fact]
    public void Open_throws_when_no_layout_answers()
    {
        var ecu = new SimulatedEc();
        var portIo = ecu.CreatePortIo(EcPortLayout.Type2Classic);
        portIo.StallInputBuffer = true;

        using var transport = new AcpiEcTransport(
            portIo,
            TestRig.TimeoutOptions(TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(10)),
            new EcMutexGate(Array.Empty<string>()));

        var ex = Assert.Throws<EcNotAvailableException>(transport.Open);
        Assert.Contains("No EC layout answered", ex.Message);
        Assert.False(transport.IsOpen);
    }

    [Fact]
    public void Open_falls_back_to_the_second_layout()
    {
        // Both layouts are offered; the backend can only reach the classic pair, so the ThinkPad
        // window attempt must be skipped rather than failing the whole open.
        var ecu = new SimulatedEc();
        var classicOnly = ecu.CreatePortIo(EcPortLayout.Type2Classic);

        using var transport = new AcpiEcTransport(
            classicOnly,
            TestRig.FastOptions(),
            new EcMutexGate(Array.Empty<string>()));

        transport.Open();

        Assert.Equal(EcPortLayout.Type2Classic, transport.CurrentLayout);
    }

    [Fact]
    public void Strict_obf_mode_times_out_when_the_output_buffer_never_fills()
    {
        var options = new EcTransportOptions
        {
            Sleep = _ => { },
            Clock = () => TimeSpan.Zero,
            UseEcMutex = false,
            RequireOutputBufferFull = true,
            FlagTimeout = TimeSpan.FromMilliseconds(50),
            PollInterval = TimeSpan.Zero,
        };

        var (transport, portIo, _) = TestRig.CreateProtocolTransport(options: options);
        transport.Open();
        portIo.StallOutputBuffer = true;   // OBF stops being raised from here on

        var ex = Assert.Throws<EcTimeoutException>(() => transport.ReadByte(EcRegisters.FanControl));
        Assert.Equal("read:obf", ex.Step);
        transport.Dispose();
    }

    [Fact]
    public void Default_mode_reads_without_waiting_for_obf_like_tpfc_233()
    {
        var (transport, portIo, _) = TestRig.CreateProtocolTransport();
        portIo.StallOutputBuffer = true;   // OBF never sets...

        transport.Open();
        var value = transport.ReadByte(EcRegisters.FanControl);   // ...yet the read still succeeds

        Assert.Equal(0x80, value);
        transport.Dispose();
    }

    [Fact]
    public void Stale_output_byte_is_drained_before_a_transaction()
    {
        var (transport, portIo, _) = TestRig.CreateProtocolTransport();
        transport.Open();

        // Something aborted a read earlier and left an unread byte in the data register.
        portIo.InjectStaleOutput(0xAA);
        Assert.True(portIo.HasPendingOutput);

        transport.WriteByte(EcRegisters.FanControl, 0x03);

        Assert.False(portIo.HasPendingOutput);
        Assert.Equal(0x03, transport.ReadByte(EcRegisters.FanControl));
        transport.Dispose();
    }

    [Fact]
    public void Read_before_open_throws()
    {
        var (transport, _, _) = TestRig.CreateProtocolTransport();

        Assert.Throws<EcNotAvailableException>(() => transport.ReadByte(EcRegisters.FanControl));
        transport.Dispose();
    }

    [Fact]
    public void Mutex_gate_is_reentrant_and_releases()
    {
        using var gate = EcMutexGate.Create(enabled: true, includeLegacy: false);

        gate.Acquire(TimeSpan.FromSeconds(1));
        gate.Acquire(TimeSpan.FromSeconds(1));   // nested, same thread
        gate.Release();
        gate.Release();

        // Re-acquirable afterwards => the mutex was really released.
        gate.Acquire(TimeSpan.FromMilliseconds(50));
        gate.Release();
    }

    [Fact]
    public void Mutex_gate_times_out_when_another_thread_holds_it()
    {
        using var gate = EcMutexGate.Create(enabled: true, includeLegacy: false);
        using var held = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();

        var holder = new Thread(() =>
        {
            gate.Acquire(TimeSpan.FromSeconds(1));
            held.Set();
            release.Wait(TimeSpan.FromSeconds(5));
            gate.Release();
        });
        holder.Start();

        Assert.True(held.Wait(TimeSpan.FromSeconds(5)));

        // Same mutex, different thread: the gate must refuse rather than corrupt EC state.
        var ex = Assert.Throws<EcBusyException>(() => gate.Acquire(TimeSpan.FromMilliseconds(20)));
        Assert.Contains("another thread", ex.Message);

        release.Set();
        holder.Join();
    }
}
