using ThinkFan.Core.Ec;

namespace ThinkFan.Core.Simulation;

/// <summary>Knobs for <see cref="SimulatedEc"/>.</summary>
public sealed class SimulatedEcOptions
{
    /// <summary>Where the simulated CPU temperature sits while idle, °C.</summary>
    public double IdleTemperatureC { get; init; } = 34;

    /// <summary>Chassis intake temperature, °C.</summary>
    public double AmbientTemperatureC { get; init; } = 25;

    /// <summary>
    /// How often the simulated Intel DTT / LENOVO LITSSVC steal the fan back, or null to disable.
    /// This is what forces the watchdog to re-assert a level on the real machine (SPEC "Intel DTT
    /// (dptftcs) + Lenovo LITSSVC run on the laptop; they may fight fan writes").
    /// </summary>
    public TimeSpan? DttOverrideInterval { get; init; } = TimeSpan.FromSeconds(6);

    /// <summary>Value DTT writes over ours. 0x80 = hand back to BIOS, which is what happens on a real machine.</summary>
    public byte DttOverrideValue { get; init; } = 0x80;

    /// <summary>Initial value of register 0x2F (0x80 = BIOS owns the fan at start-up).</summary>
    public byte InitialFanControl { get; init; } = 0x80;

    /// <summary>Plausible sensor value for "no sensor here" (matches TPFC's 0x80 sentinel).</summary>
    public byte AbsentSensor { get; init; } = 0x80;
}

/// <summary>
/// Register-level model of a single-fan ThinkPad EC: the fan control byte, fan select, RPM word,
/// temperature sensors, plus the firmware behaviours that make the real machine awkward
/// (BIOS curve when nothing owns the fan, DTT grabbing the fan back).
/// </summary>
/// <remarks>
/// Exposes <see cref="Read"/> / <see cref="Write"/> for tests, and drives an
/// <see cref="IPortIo"/>-level view through <see cref="CreatePortIo"/>. Never touches hardware.
/// </remarks>
public sealed class SimulatedEc
{
    private readonly object _sync = new();
    private readonly byte[] _registers = new byte[256];
    private readonly SimulatedEcOptions _options;
    private TimeSpan _dttTimer;
    private double _temperature;

    /// <summary>Creates the simulated controller.</summary>
    public SimulatedEc(SimulatedEcOptions? options = null)
    {
        _options = options ?? new SimulatedEcOptions();
        Plant = new ThermalPlant
        {
            AmbientC = _options.AmbientTemperatureC,
        };
        _temperature = _options.IdleTemperatureC;
        Reset();
    }

    /// <summary>The thermal model behind the register file.</summary>
    public ThermalPlant Plant { get; }

    /// <summary>Number of times the DTT stand-in overwrote the fan control byte.</summary>
    public int DttOverrideCount { get; private set; }

    /// <summary>Writes per register, for assertions ("the watchdog did re-assert").</summary>
    public IReadOnlyDictionary<byte, int> WriteCounts
    {
        get
        {
            lock (_sync) return new Dictionary<byte, int>(_writeCounts);
        }
    }

    private readonly Dictionary<byte, int> _writeCounts = new();

    /// <summary>Restores power-on values: BIOS owns the fan, nothing selected.</summary>
    public void Reset()
    {
        lock (_sync)
        {
            Array.Clear(_registers);
            _registers[EcRegisters.FanControl] = _options.InitialFanControl;
            _registers[EcRegisters.FanSelect] = EcRegisters.FanSelectFan1;
            _dttTimer = TimeSpan.Zero;
            _writeCounts.Clear();
            DttOverrideCount = 0;
            RefreshSensors();
        }
    }

    /// <summary>Reads a register as the EC would report it.</summary>
    public byte Read(byte register)
    {
        lock (_sync)
        {
            if (register == EcRegisters.FanRpmLow || register == EcRegisters.FanRpmHigh)
                RefreshRpm();

            return _registers[register];
        }
    }

    /// <summary>Writes a register as a program would.</summary>
    public void Write(byte register, byte value)
    {
        lock (_sync)
        {
            // A write to the select register or the RPM word does not stick: the EC owns them.
            if (register is EcRegisters.FanRpmLow or EcRegisters.FanRpmHigh) return;

            _registers[register] = value;
            _writeCounts[register] = _writeCounts.TryGetValue(register, out var n) ? n + 1 : 1;
        }
    }

    /// <summary>
    /// Advances simulated time: thermal model, fan spin-up, sensor refresh, and the periodic
    /// DTT override that resets the fan control byte.
    /// </summary>
    public void Advance(TimeSpan elapsed)
    {
        if (elapsed <= TimeSpan.Zero) return;

        lock (_sync)
        {
            Plant.Advance(elapsed, _registers[EcRegisters.FanControl]);
            _temperature = Plant.CpuTemperatureC;

            RefreshSensors();
            RefreshRpm();

            if (_options.DttOverrideInterval is { } interval && interval > TimeSpan.Zero)
            {
                _dttTimer += elapsed;
                while (_dttTimer >= interval)
                {
                    _dttTimer -= interval;
                    OverrideFanControl(_options.DttOverrideValue);
                }
            }
        }
    }

    /// <summary>Simulates DTT/LITSSVC stealing the fan control byte.</summary>
    public void OverrideFanControl(byte value)
    {
        _registers[EcRegisters.FanControl] = value;
        DttOverrideCount++;
    }

    /// <summary>Current simulated CPU temperature, °C.</summary>
    public double TemperatureC
    {
        get { lock (_sync) return _temperature; }
    }

    /// <summary>Current simulated fan RPM.</summary>
    public double Rpm
    {
        get { lock (_sync) return Plant.FanRpm; }
    }

    /// <summary>Creates the port-level view: a simulated ACPI EC behind the real protocol code.</summary>
    public SimulatedPortIo CreatePortIo(EcPortLayout? layout = null) => new(this, layout ?? EcPortLayout.Type2Classic);

    private void RefreshSensors()
    {
        var cpu = (byte)Math.Clamp(Math.Round(_temperature), 0, 127);
        var ambient = (byte)Math.Clamp(Math.Round(Plant.AmbientC), 0, 127);

        // Sensor identities follow TPFC 2.3.3's table (fancontrol/fancontrol.cpp:110-121):
        // 0x78 cpu, 0x79 aps, 0x7A crd, 0x7B gpu, 0x7C bat, 0x7D x7d, 0x7E bat, 0x7F x7f.
        _registers[EcRegisters.Temp0 + 0] = cpu;
        _registers[EcRegisters.Temp0 + 1] = Subtract(cpu, 4);       // aps
        _registers[EcRegisters.Temp0 + 2] = Add(ambient, 2);        // crd
        _registers[EcRegisters.Temp0 + 3] = Subtract(cpu, 7);       // gpu
        _registers[EcRegisters.Temp0 + 4] = Add(ambient, 3);        // bat
        _registers[EcRegisters.Temp0 + 5] = _options.AbsentSensor;  // x7d
        _registers[EcRegisters.Temp0 + 6] = _options.AbsentSensor;  // bat
        _registers[EcRegisters.Temp0 + 7] = _options.AbsentSensor;  // x7f

        // Extended sensors 0xC0..0xC3: only 0xC0 reports something on this class of machine.
        _registers[EcRegisters.TempExtended0 + 0] = Subtract(cpu, 6);   // bus
        _registers[EcRegisters.TempExtended0 + 1] = _options.AbsentSensor;
        _registers[EcRegisters.TempExtended0 + 2] = _options.AbsentSensor;
        _registers[EcRegisters.TempExtended0 + 3] = _options.AbsentSensor;
    }

    private void RefreshRpm()
    {
        // The RPM word is shared by both fans and selected through 0x31; a single-fan machine
        // reports 0 for "fan 2" (TPFC reads both unconditionally, fanstuff.cpp:657-692).
        var selectedFan2 = _registers[EcRegisters.FanSelect] == EcRegisters.FanSelectFan2;
        var rpm = selectedFan2 ? 0 : (int)Math.Round(Plant.FanRpm);

        _registers[EcRegisters.FanRpmLow] = (byte)(rpm & 0xFF);
        _registers[EcRegisters.FanRpmHigh] = (byte)((rpm >> 8) & 0xFF);
    }

    private static byte Add(byte value, int delta) => (byte)Math.Clamp(value + delta, 0, 127);

    private static byte Subtract(byte value, int delta) => (byte)Math.Clamp(value - delta, 0, 127);
}
