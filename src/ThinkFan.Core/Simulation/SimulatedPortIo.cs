using ThinkFan.Core.Ec;

namespace ThinkFan.Core.Simulation;

/// <summary>
/// An ACPI-EC request/response state machine sitting in front of <see cref="SimulatedEc"/>,
/// so the real protocol code in <see cref="AcpiEcTransport"/> can be tested end to end
/// without hardware.
/// </summary>
/// <remarks>
/// Implements exactly the handshake TPFC 2.3.3 drives (fancontrol/portio.cpp:68-158):
/// command byte to the control port, address byte to the data port, data byte to/from the data
/// port, with IBF cleared once the EC has consumed a byte and OBF set while a read result waits.
/// Fault injection (<see cref="StallInputBuffer"/>, <see cref="StallOutputBuffer"/>) lets tests
/// reach every timeout branch.
/// </remarks>
public sealed class SimulatedPortIo : IPortIo
{
    private enum Phase
    {
        Idle,
        ReadAddress,
        WriteAddress,
        WriteData,
    }

    private readonly object _sync = new();
    private Phase _phase = Phase.Idle;
    private byte _address;
    private byte _output;
    private bool _obf;
    private bool _ibf;
    private byte _lastStatus;

    /// <summary>Creates a port view over a simulated controller.</summary>
    public SimulatedPortIo(SimulatedEc ecu, EcPortLayout layout)
    {
        Ecu = ecu ?? throw new ArgumentNullException(nameof(ecu));
        Layout = layout;
    }

    /// <summary>The register-level model behind this port view.</summary>
    public SimulatedEc Ecu { get; }

    /// <summary>The port pair this backend answers on.</summary>
    public EcPortLayout Layout { get; }

    /// <inheritdoc />
    public string Name => $"Simulator:{Layout.Name}";

    /// <summary>When set, IBF never clears: every transaction times out.</summary>
    public bool StallInputBuffer { get; set; }

    /// <summary>When set, the output buffer never fills: strict OBF waits time out.</summary>
    public bool StallOutputBuffer { get; set; }

    /// <summary>When set, the first status read after data becomes available reports OBF (stale byte).</summary>
    public bool LeaveStaleOutput { get; set; }

    /// <summary>Number of control-port reads (status polls), for assertions.</summary>
    public long StatusPolls { get; private set; }

    /// <inheritdoc />
    public bool CanAccess(EcPortLayout layout) =>
        layout.ControlPort == Layout.ControlPort && layout.DataPort == Layout.DataPort;

    /// <inheritdoc />
    public byte ReadPort(ushort port)
    {
        lock (_sync)
        {
            if (port == Layout.ControlPort)
            {
                StatusPolls++;
                _lastStatus = BuildStatus();
                return _lastStatus;
            }

            if (port != Layout.DataPort)
                throw new EcTransportException($"Simulated EC has no port 0x{port:X4}.", null, "read-port");

            if (_obf)
            {
                _obf = LeaveStaleOutput;
                return _output;
            }

            return 0xFF;
        }
    }

    /// <inheritdoc />
    public void WritePort(ushort port, byte value)
    {
        lock (_sync)
        {
            if (port == Layout.ControlPort)
            {
                HandleCommand(value);
                return;
            }

            if (port != Layout.DataPort)
                throw new EcTransportException($"Simulated EC has no port 0x{port:X4}.", null, "write-port");

            HandleData(value);
        }
    }

    /// <summary>
    /// Builds the status byte and performs the "the EC has consumed the byte" transition that a
    /// real controller does within microseconds.
    /// </summary>
    private byte BuildStatus()
    {
        byte status = 0;

        if (_ibf && !StallInputBuffer)
            _ibf = false;          // consumed since the last poll

        if (_ibf) status |= AcpiEc.FlagInputBufferFull;
        if (_obf) status |= AcpiEc.FlagOutputBufferFull;

        return status;
    }

    private void HandleCommand(byte command)
    {
        _ibf = true;

        _phase = command switch
        {
            AcpiEc.CommandRead => Phase.ReadAddress,
            AcpiEc.CommandWrite => Phase.WriteAddress,
            _ => Phase.Idle,
        };
    }

    private void HandleData(byte value)
    {
        switch (_phase)
        {
            case Phase.ReadAddress:
                _address = value;
                _output = Ecu.Read(value);
                _obf = !StallOutputBuffer;
                _phase = Phase.Idle;
                _ibf = true;
                break;

            case Phase.WriteAddress:
                _address = value;
                _phase = Phase.WriteData;
                _ibf = true;
                break;

            case Phase.WriteData:
                Ecu.Write(_address, value);
                _phase = Phase.Idle;
                _ibf = true;
                break;

            default:
                // Stray data byte with no command outstanding: a real EC ignores it.
                break;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        // Nothing unmanaged to release.
    }
}
