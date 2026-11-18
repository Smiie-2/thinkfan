using ThinkFan.Core.Ec;
using ThinkFan.Core.Simulation;

namespace ThinkFan.Core.Simulation;

/// <summary>
/// Byte-level fake EC: an <see cref="IEcTransport"/> straight onto <see cref="SimulatedEc"/>,
/// skipping the ACPI port protocol.
/// </summary>
/// <remarks>
/// Two fakes exist for two jobs:
/// <list type="bullet">
/// <item><see cref="SimulatedPortIo"/> exercises the real <see cref="AcpiEcTransport"/> protocol
/// code (IBF/OBF handshake, timeouts, layout fallback).</item>
/// <item>this one is the fast path for tests about behaviour above the protocol — curves,
/// profiles, safety — and can inject read/write faults directly.</item>
/// </list>
/// Neither ever touches real hardware.
/// </remarks>
public sealed class FakeEcTransport : IEcTransport
{
    private int _readFailuresRemaining;
    private int _writeFailuresRemaining;
    private bool _disposed;

    /// <summary>Creates a fake over a simulated controller.</summary>
    public FakeEcTransport(SimulatedEc? ecu = null, EcTransportOptions? options = null)
    {
        Ecu = ecu ?? new SimulatedEc();
        Options = options ?? new EcTransportOptions();
    }

    /// <summary>The simulated controller behind this transport.</summary>
    public SimulatedEc Ecu { get; }

    /// <summary>Options the higher layers were given (timing, mutex).</summary>
    public EcTransportOptions Options { get; }

    /// <inheritdoc />
    public string Name => "FakeEc";

    /// <inheritdoc />
    public bool IsOpen { get; private set; }

    /// <summary>Total successful register reads.</summary>
    public long Reads { get; private set; }

    /// <summary>Total successful register writes.</summary>
    public long Writes { get; private set; }

    /// <summary>Registers written, in order (a write log for assertions).</summary>
    public List<(byte Register, byte Value)> WriteLog { get; } = new();

    /// <summary>Makes the next <paramref name="count"/> reads throw.</summary>
    public void FailNextReads(int count) => _readFailuresRemaining = count;

    /// <summary>Makes the next <paramref name="count"/> writes throw.</summary>
    public void FailNextWrites(int count) => _writeFailuresRemaining = count;

    /// <summary>Makes every read throw from now on.</summary>
    public bool FailAllReads { get; set; }

    /// <summary>Makes every write throw from now on.</summary>
    public bool FailAllWrites { get; set; }

    /// <inheritdoc />
    public void Open()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        IsOpen = true;
    }

    /// <inheritdoc />
    public byte ReadByte(byte register)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        EnsureOpen();

        if (FailAllReads)
            throw new EcTransportException("Injected read failure.", register, "fake-read");

        if (_readFailuresRemaining > 0)
        {
            _readFailuresRemaining--;
            throw new EcTransportException("Injected transient read failure.", register, "fake-read");
        }

        Reads++;
        return Ecu.Read(register);
    }

    /// <inheritdoc />
    public void WriteByte(byte register, byte value)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        EnsureOpen();

        if (FailAllWrites)
            throw new EcTransportException("Injected write failure.", register, "fake-write");

        if (_writeFailuresRemaining > 0)
        {
            _writeFailuresRemaining--;
            throw new EcTransportException("Injected transient write failure.", register, "fake-write");
        }

        Writes++;
        WriteLog.Add((register, value));
        Ecu.Write(register, value);
    }

    private void EnsureOpen()
    {
        if (!IsOpen) Open();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _disposed = true;
    }
}
