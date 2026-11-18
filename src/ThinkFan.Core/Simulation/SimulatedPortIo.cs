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
/// <para>
/// OBF is only a <i>status</i> flag here, exactly as on real hardware: the result byte sits in the
/// data register either way, and reading the data port consumes it. That is what lets a test show
/// that the strict-OBF mode waits while TPFC's default read does not.
/// </para>
/// <para>Fault injection (<see cref="StallInputBuffer"/>, <see cref="StallOutputBuffer"/>,
/// <see cref="InjectStaleOutput"/>) lets tests reach every timeout and recovery branch.</para>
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
    private bool _outputPending;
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

    /// <summary>When set, a completed read never raises OBF: only waits that require OBF will time out.</summary>
    public bool StallOutputBuffer { get; set; }

    /// <summary>Number of control-port reads (status polls), for assertions.</summary>
    public long StatusPolls { get; private set; }

    /// <summary>Number of data-port reads, for assertions.</summary>
    public long DataReads { get; private set; }

    /// <summary>Last status byte handed out, for assertions.</summary>
    public byte LastStatus => _lastStatus;

    /// <inheritdoc />
    public bool CanAccess(EcPortLayout layout) =>
        layout.ControlPort == Layout.ControlPort && layout.DataPort == Layout.DataPort;

    /// <summary>
    /// Leaves an unread byte in the output buffer, as an interrupted transaction would.
    /// The next data-port read consumes it.
    /// </summary>
    public void InjectStaleOutput(byte value)
    {
        lock (_sync)
        {
            _output = value;
            _outputPending = true;
        }
    }

    /// <summary>True while a result byte is waiting in the data register.</summary>
    public bool HasPendingOutput
    {
        get { lock (_sync) return _outputPending; }
    }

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

            DataReads++;

            if (!_outputPending) return 0xFF;

            _outputPending = false;
            return _output;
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
        if (_outputPending && !StallOutputBuffer) status |= AcpiEc.FlagOutputBufferFull;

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
                _outputPending = true;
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
