using System.Diagnostics;

namespace ThinkFan.Core.Ec;

/// <summary>
/// ACPI EC byte protocol (command 0x80 = read, 0x81 = write) over a pair of IO ports,
/// with the IBF/OBF waits, timeouts and layout fallback that TPFanCtrl2 2.3.3 uses.
/// </summary>
/// <remarks>
/// Step order is copied from TPFC 2.3.3 fancontrol/portio.cpp:
/// <code>
/// read : wait(IBF|OBF clear) -> ctrl=0x80 -> wait(IBF clear) -> data=offset -> wait(IBF clear) -> data
/// write: wait(IBF|OBF clear) -> ctrl=0x81 -> wait(IBF clear) -> data=offset -> wait(IBF clear) -> data=value -> wait(IBF clear)
/// </code>
/// (portio.cpp:68-158). Two deliberate differences, both documented in docs/EC-NOTES.md:
/// <list type="number">
/// <item>Failures throw (<see cref="EcTimeoutException"/>) instead of returning false, so no caller
/// can mistake a timeout for a good sample.</item>
/// <item>A stale output buffer is drained before a transaction starts (mews-se 2.7.0
/// fancontrol/portio.cpp:239-256) so one aborted read cannot poison the next one.</item>
/// </list>
/// </remarks>
public class AcpiEcTransport : IExclusiveEcTransport
{
    private readonly IPortIo _portIo;
    private readonly EcTransportOptions _options;
    private readonly EcMutexGate _mutex;
    private EcPortLayout _layout;
    private bool _disposed;

    /// <summary>Creates the transport over a port backend.</summary>
    public AcpiEcTransport(IPortIo portIo, EcTransportOptions? options = null, EcMutexGate? mutex = null)
    {
        _portIo = portIo ?? throw new ArgumentNullException(nameof(portIo));
        _options = options ?? new EcTransportOptions();
        _mutex = mutex ?? EcMutexGate.Create(_options.UseEcMutex);
        _layout = default;
    }

    /// <inheritdoc />
    public string Name => $"{_portIo.Name}:{(_layout.Name is { Length: > 0 } n ? n : "unprobed")}";

    /// <inheritdoc />
    public bool IsOpen => _layout.Name is { Length: > 0 };

    /// <summary>Port pair currently in use (default until <see cref="Open"/> succeeds).</summary>
    public EcPortLayout CurrentLayout => _layout;

    /// <summary>Registers the mutex is holding right now (diagnostics).</summary>
    public IReadOnlyList<string> MutexNames => _mutex.Names;

    /// <summary>Number of transactions attempted (diagnostics/tests).</summary>
    public long ReadCount { get; private set; }

    /// <summary>Number of writes attempted (diagnostics/tests).</summary>
    public long WriteCount { get; private set; }

    /// <summary>Holds the cooperative EC mutex across a synchronous multi-register operation.</summary>
    public T RunExclusive<T>(Func<T> operation)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        EnsureOpen();
        using var lease = AcquireMutex();
        return operation();
    }

    /// <inheritdoc />
    public void Open()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var failures = new List<Exception>();

        // Probing is EC access too: take the shared mutex so a probe cannot collide with
        // Lenovo LITSSVC reading the same registers.
        using var lease = AcquireMutex();

        foreach (var layout in _options.Layouts)
        {
            if (!_portIo.CanAccess(layout)) continue;

            _layout = layout;
            try
            {
                // A single transaction proves the ports are live: command accepted, address
                // accepted, data returned. TPFC never probes; it discovers the layout from the
                // first timeout (portio.cpp:78-91), which costs a second of latency per attempt.
                ReadByteUnlocked(EcRegisters.FanControl);
                return;
            }
            catch (EcTransportException ex)
            {
                failures.Add(ex);
            }
        }

        _layout = default;

        var detail = failures.Count == 0
            ? $"backend '{_portIo.Name}' cannot access any known EC port layout"
            : string.Join("; ", failures.Select(f => f.Message));

        throw new EcNotAvailableException($"No EC layout answered ({detail}).", failures.Count == 1 ? failures[0] : null);
    }

    /// <inheritdoc />
    public byte ReadByte(byte register)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        EnsureOpen();

        using var lease = AcquireMutex();
        ReadCount++;
        return ReadByteUnlocked(register);
    }

    /// <inheritdoc />
    public void WriteByte(byte register, byte value)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        EnsureOpen();

        using var lease = AcquireMutex();
        WriteCount++;
        WriteByteUnlocked(register, value);
    }

    private void EnsureOpen()
    {
        if (!IsOpen)
            throw new EcNotAvailableException("EC transport is not open; call Open() first.");
    }

    private MutexLease AcquireMutex()
    {
        if (_mutex.IsNoOp) return default;

        _mutex.Acquire(_options.MutexTimeout);
        return new MutexLease(_mutex);
    }

    private byte ReadByteUnlocked(byte register)
    {
        var ctrl = _layout.ControlPort;
        var data = _layout.DataPort;

        WaitForControllerReady(ctrl, data, register, "read");

        _portIo.WritePort(ctrl, AcpiEc.CommandRead);
        WaitForFlag(ctrl, AcpiEc.FlagInputBufferFull, wantSet: false, register, "read:command");

        _portIo.WritePort(data, register);
        WaitForFlag(ctrl, AcpiEc.FlagInputBufferFull, wantSet: false, register, "read:address");

        if (_options.RequireOutputBufferFull)
            WaitForFlag(ctrl, AcpiEc.FlagOutputBufferFull, wantSet: true, register, "read:obf");

        return _portIo.ReadPort(data);
    }

    private void WriteByteUnlocked(byte register, byte value)
    {
        var ctrl = _layout.ControlPort;
        var data = _layout.DataPort;

        WaitForControllerReady(ctrl, data, register, "write");

        _portIo.WritePort(ctrl, AcpiEc.CommandWrite);
        WaitForFlag(ctrl, AcpiEc.FlagInputBufferFull, wantSet: false, register, "write:command");

        _portIo.WritePort(data, register);
        WaitForFlag(ctrl, AcpiEc.FlagInputBufferFull, wantSet: false, register, "write:address");

        _portIo.WritePort(data, value);
        WaitForFlag(ctrl, AcpiEc.FlagInputBufferFull, wantSet: false, register, "write:data");
    }

    /// <summary>
    /// Waits until IBF is clear, discarding a stale output byte first when enabled.
    /// portio.cpp:77-91 waits for IBF|OBF to be clear; draining keeps that reachable after an
    /// interrupted read (mews-se 2.7.0 portio.cpp:239-256).
    /// </summary>
    private void WaitForControllerReady(ushort ctrl, ushort data, byte register, string op)
    {
        if (!_options.DrainStaleOutput)
        {
            WaitForFlag(ctrl, AcpiEc.FlagInputBufferFull | AcpiEc.FlagOutputBufferFull,
                wantSet: false, register, $"{op}:ready");
            return;
        }

        var deadline = _options.Clock() + _options.FlagTimeout;
        var iterations = 0;
        var maxIterations = MaxPollIterations();

        while (true)
        {
            var status = _portIo.ReadPort(ctrl);

            if ((status & AcpiEc.FlagOutputBufferFull) != 0)
            {
                _portIo.ReadPort(data);      // discard the stale byte
            }
            else if ((status & AcpiEc.FlagInputBufferFull) == 0)
            {
                return;
            }

            if (_options.Clock() >= deadline || ++iterations >= maxIterations)
                throw Timeout(op, register, status);

            _options.Sleep(_options.PollInterval);
        }
    }

    private void WaitForFlag(ushort ctrl, byte flag, bool wantSet, byte register, string step)
    {
        var deadline = _options.Clock() + _options.FlagTimeout;
        var iterations = 0;
        var maxIterations = MaxPollIterations();

        while (true)
        {
            var status = _portIo.ReadPort(ctrl);
            var isSet = (status & flag) != 0;

            if (isSet == wantSet) return;

            // A clock that does not advance (injected time in tests) must still not spin forever.
            if (_options.Clock() >= deadline || ++iterations >= maxIterations)
                throw Timeout(step, register, status);

            _options.Sleep(_options.PollInterval);
        }
    }

    /// <summary>Upper bound on a wait loop, so a frozen injected clock cannot hang a caller.</summary>
    private int MaxPollIterations()
    {
        var step = _options.PollInterval > TimeSpan.Zero ? _options.PollInterval : TimeSpan.FromMilliseconds(10);
        return (int)Math.Clamp(_options.FlagTimeout / step + 2, 2, 100_000);
    }

    private EcTimeoutException Timeout(string step, byte register, byte status) =>
        new($"EC {step} timed out after {_options.FlagTimeout.TotalMilliseconds:0} ms on {_layout.Name} " +
            $"(register 0x{register:X2}, status 0x{status:X2}).",
            register, step, _options.FlagTimeout);

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _mutex.Dispose();
        _portIo.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>Releases the mutex once, no matter how the block exits.</summary>
    private readonly struct MutexLease : IDisposable
    {
        private readonly EcMutexGate? _gate;

        public MutexLease(EcMutexGate gate) => _gate = gate;

        public void Dispose()
        {
            if (_gate is null) return;
            try
            {
                _gate.Release();
            }
            catch (Exception ex) when (ex is InvalidOperationException or ApplicationException)
            {
                Debug.WriteLine($"EC mutex release failed: {ex.Message}");
            }
        }
    }
}
