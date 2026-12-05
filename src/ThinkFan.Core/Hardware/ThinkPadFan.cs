using ThinkFan.Core.Ec;

namespace ThinkFan.Core.Hardware;

/// <summary>Behaviour knobs for <see cref="ThinkPadFan"/>.</summary>
public sealed class ThinkPadFanOptions
{
    /// <summary>
    /// Single-fan machine: only fan 1 is selected and read, and a level write is not mirrored to
    /// fan 2. The SPEC's target (E14 Gen 6, 21M7) has one fan. TPFC 2.3.3 is "Dual Fan" and writes
    /// both legs unconditionally (fancontrol/fanstuff.cpp:431-462); this is the difference.
    /// </summary>
    public bool SingleFan { get; init; } = true;

    /// <summary>Single-fan EC with dedicated registers; never access the selector.</summary>
    public bool UseDedicatedFanRegisters { get; init; }

    /// <summary>
    /// Number of level-write attempts before reporting failure. TPFC loops five times, sleeping
    /// 300 ms between tries, because a concurrent writer can win the race (fanstuff.cpp:431-462).
    /// </summary>
    public int WriteAttempts { get; init; } = 5;

    /// <summary>Delay between write attempts. fanstuff.cpp:461 (<c>::Sleep(300)</c>).</summary>
    public TimeSpan WriteRetryDelay { get; init; } = TimeSpan.FromMilliseconds(300);

    /// <summary>Delay after switching the fan select register. fanstuff.cpp:436,441,452 (100 ms).</summary>
    public TimeSpan SelectSettleDelay { get; init; } = TimeSpan.FromMilliseconds(100);

    /// <summary>
    /// Allow writing 0x40 (level 64). TPFC calls it "extreme and may be an *unsupported* and
    /// *damaging* mode" (TPFanControl.ini:226-232), so it is off unless explicitly enabled.
    /// </summary>
    public bool AllowFullSpeedLevel { get; init; }

    /// <summary>
    /// Read the four extended sensors at 0xC0..0xC3. TPFC skips them with <c>NoExtSensor=1</c>
    /// (fancontrol/fanstuff.cpp:726, TPFanControl.ini:86-92).
    /// </summary>
    public bool ReadExtendedSensors { get; init; } = true;

    /// <summary>Delay hook, replaced in simulations.</summary>
    public Action<TimeSpan> Sleep { get; init; } = delay =>
    {
        if (delay > TimeSpan.Zero) Thread.Sleep(delay);
    };
}

/// <summary>
/// The fan as the application sees it: coherent snapshots and level writes over
/// <see cref="IEcTransport"/>, with TPFC 2.3.3's register dance.
/// </summary>
/// <remarks>
/// <para>Reading a snapshot follows <c>ReadEcRaw</c> (fancontrol/fanstuff.cpp:638-843): read the
/// control byte, select fan 1, read the 16-bit RPM word, then every sensor. TPFC additionally
/// reads fan 2 first; single-fan mode skips that.</para>
/// <para>Writing a level follows <c>SetFan</c> (fanstuff.cpp:410-502): select fan 1, write the
/// level, read the control byte back, and retry a few times because Intel DTT or LENOVO LITSSVC
/// may overwrite the register between our write and the read back.</para>
/// <para>Like TPFC, a level of <see cref="FanLevel.BiosAuto"/> is a plain byte write to 0x2F: the
/// EC firmware then resumes its own curve.</para>
/// </remarks>
public sealed class ThinkPadFan : IFanHardware
{
    private readonly IEcTransport _transport;
    private readonly ThinkPadFanOptions _options;
    private bool _disposed;

    /// <summary>Creates the model over a transport.</summary>
    public ThinkPadFan(IEcTransport transport, ThinkPadFanOptions? options = null)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _options = options ?? new ThinkPadFanOptions();
        if (_options.UseDedicatedFanRegisters && !_options.SingleFan)
            throw new ArgumentException("Dedicated registers require a single fan.", nameof(options));
    }

    /// <summary>Transport in use (diagnostics).</summary>
    public IEcTransport Transport => _transport;

    /// <inheritdoc />
    public string Name => _transport.Name;

    /// <inheritdoc />
    public T RunExclusive<T>(Func<T> operation) =>
        _transport is IExclusiveEcTransport exclusive ? exclusive.RunExclusive(operation) : operation();

    /// <summary>Number of consecutive level-write failures, for the safety controller.</summary>
    public int ConsecutiveWriteFailures { get; private set; }

    /// <summary>
    /// Reads one coherent snapshot: control byte, RPM, every sensor.
    /// </summary>
    /// <exception cref="EcTransportException">Any EC access failed. No partial snapshot is returned.</exception>
    public EcSnapshot ReadSnapshot()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var control = FanLevel.FromRaw(_transport.ReadByte(EcRegisters.FanControl));

        FanLevel? second = null;
        if (!_options.SingleFan)
        {
            second = FanLevel.FromRaw(ReadFanControlFor(EcRegisters.FanSelectFan2));
        }

        var rpm = ReadFanRpm(out var rpmPlausible);
        var temperatures = ReadTemperatures();

        return new EcSnapshot(control, second, rpmPlausible ? rpm : -1, temperatures);
    }

    /// <summary>
    /// Reads only the control byte — the cheapest way for a watchdog to notice that something
    /// else took the fan away.
    /// </summary>
    public FanLevel ReadControl() => FanLevel.FromRaw(_transport.ReadByte(EcRegisters.FanControl));

    /// <summary>Reads the fan 1 RPM word directly.</summary>
    public int ReadRpm()
    {
        var rpm = ReadFanRpm(out var plausible);
        return plausible ? rpm : -1;
    }

    /// <summary>
    /// Sets the fan control byte, retrying until the read-back matches.
    /// </summary>
    /// <param name="level">Level or <see cref="FanLevel.BiosAuto"/>.</param>
    /// <returns>True when the EC acknowledged the level.</returns>
    /// <exception cref="EcTransportException">The bus itself failed (timeouts, mutex); the level state is unknown.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Full speed requested without opting in.</exception>
    public bool TrySetControl(FanLevel level)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (level.IsFullSpeed && !_options.AllowFullSpeedLevel)
            throw new ArgumentOutOfRangeException(nameof(level), level.Value,
                "Level 0x40 (64) is documented by TPFC as possibly unsupported/damaging; " +
                "set ThinkPadFanOptions.AllowFullSpeedLevel to permit it.");

        var attempts = Math.Max(1, _options.WriteAttempts);

        for (var attempt = 0; attempt < attempts; attempt++)
        {
            if (attempt > 0) _options.Sleep(_options.WriteRetryDelay);

            // Select fan 1 first, exactly as TPFC does before every control write
            // (fancontrol/fanstuff.cpp:433-434, :449). The EC applies 0x2F to the selected fan.
            WriteFanSelect(EcRegisters.FanSelectFan1);
            _transport.WriteByte(EcRegisters.FanControl, level.Raw);

            if (!_options.SingleFan)
            {
                // TPFC's second leg: fan 2 gets the same level, then the selection goes back.
                WriteFanSelect(EcRegisters.FanSelectFan2);
                _transport.WriteByte(EcRegisters.FanControl, level.Raw);
                WriteFanSelect(EcRegisters.FanSelectFan1);
            }

            if (FanLevel.FromRaw(_transport.ReadByte(EcRegisters.FanControl)) == level)
            {
                ConsecutiveWriteFailures = 0;
                return true;
            }
        }

        ConsecutiveWriteFailures++;
        return false;
    }

    /// <summary>Sets the fan control byte and throws when the EC did not take it.</summary>
    public void SetControl(FanLevel level)
    {
        if (!TrySetControl(level))
            throw new EcTransportException(
                $"EC did not accept fan control 0x{level.Raw:X2} after {_options.WriteAttempts} attempts " +
                "(another process such as Intel DTT may be fighting the register).",
                EcRegisters.FanControl, "write-verify");
    }

    /// <summary>Hands the fan back to the BIOS (writes 0x80 to 0x2F).</summary>
    public bool HandToBios() => TrySetControl(FanLevel.BiosAuto);

    /// <summary>True when the BIOS currently owns the fan.</summary>
    public bool IsBiosControlled() => ReadControl().IsBiosAuto;

    private byte ReadFanControlFor(byte select)
    {
        WriteFanSelect(select);
        try
        {
            return _transport.ReadByte(EcRegisters.FanControl);
        }
        finally
        {
            WriteFanSelect(EcRegisters.FanSelectFan1);
        }
    }

    private void WriteFanSelect(byte select)
    {
        if (_options.UseDedicatedFanRegisters) return;
        if (_transport.ReadByte(EcRegisters.FanSelect) == select) return;

        _transport.WriteByte(EcRegisters.FanSelect, select);
        _options.Sleep(_options.SelectSettleDelay);
    }

    private int ReadFanRpm(out bool plausible)
    {
        WriteFanSelect(EcRegisters.FanSelectFan1);

        var lo = _transport.ReadByte(EcRegisters.FanRpmLow);
        var hi = _transport.ReadByte(EcRegisters.FanRpmHigh);
        var rpm = (hi << 8) | lo;

        // TPFC treats anything above 0x1FFF as garbage and reuses the last sample
        // (fancontrol/fanstuff.cpp:129-131).
        plausible = rpm <= EcRegisters.MaxPlausibleRpm;
        return rpm;
    }

    private IReadOnlyList<TemperatureReading> ReadTemperatures()
    {
        var count = _options.ReadExtendedSensors ? EcSensors.All.Count : EcRegisters.MainSensorCount;
        var readings = new List<TemperatureReading>(count);

        for (var i = 0; i < count; i++)
        {
            var sensor = EcSensors.All[i];
            var raw = _transport.ReadByte(sensor.Register);

            // 0x80 is TPFC's "not present" sentinel and anything >= 128 is out of range
            // (fancontrol/fanstuff.cpp:59, :73, :155).
            int? celsius = raw is EcRegisters.SensorAbsent or 0 || raw >= 128 ? null : raw;
            readings.Add(new TemperatureReading(sensor.Register, sensor.Name, celsius));
        }

        return readings;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _transport.Dispose();
        GC.SuppressFinalize(this);
    }
}
