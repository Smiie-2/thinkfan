using ThinkFan.Core.Ec;

namespace ThinkFan.Core.Hardware;

/// <summary>Identity of one EC temperature sensor, using TPFC 2.3.3's table.</summary>
/// <param name="Register">EC register offset.</param>
/// <param name="Name">3-letter name TPFC prints (fancontrol/fancontrol.cpp:104-119).</param>
public readonly record struct EcSensor(byte Register, string Name);

/// <summary>
/// The 12 temperature sensors TPFC 2.3.3 reads: 0x78..0x7F then 0xC0..0xC3
/// (fancontrol/fanstuff.cpp:704-740).
/// </summary>
public static class EcSensors
{
    /// <summary>
    /// Sensor table in TPFC order. Names are from fancontrol/fancontrol.cpp:104-119; the
    /// E14 Gen 6 has fewer physical sensors, so several read <see cref="EcRegisters.SensorAbsent"/>.
    /// </summary>
    public static readonly IReadOnlyList<EcSensor> All = new[]
    {
        new EcSensor(EcRegisters.Temp0 + 0, "cpu"),
        new EcSensor(EcRegisters.Temp0 + 1, "aps"),
        new EcSensor(EcRegisters.Temp0 + 2, "crd"),
        new EcSensor(EcRegisters.Temp0 + 3, "gpu"),
        new EcSensor(EcRegisters.Temp0 + 4, "bat"),
        new EcSensor(EcRegisters.Temp0 + 5, "x7d"),
        new EcSensor(EcRegisters.Temp0 + 6, "bat"),
        new EcSensor(EcRegisters.Temp0 + 7, "x7f"),
        new EcSensor(EcRegisters.TempExtended0 + 0, "bus"),
        new EcSensor(EcRegisters.TempExtended0 + 1, "pci"),
        new EcSensor(EcRegisters.TempExtended0 + 2, "pwr"),
        new EcSensor(EcRegisters.TempExtended0 + 3, "xc3"),
    };

    /// <summary>Register of the CPU sensor (0x78), the one TPFC's default curve keys on.</summary>
    public static EcSensor Cpu => All[0];
}

/// <summary>One temperature reading, after the "absent" filter TPFC applies.</summary>
/// <param name="Register">EC register.</param>
/// <param name="Name">Sensor name.</param>
/// <param name="Celsius">Temperature, or null when the sensor reports absent/invalid.</param>
public readonly record struct TemperatureReading(byte Register, string Name, int? Celsius)
{
    /// <summary>True when the sensor returned a usable value.</summary>
    public bool IsValid => Celsius is >= 0 and < 128;
}

/// <summary>One coherent snapshot of the EC: fan state plus every sensor.</summary>
public sealed class EcSnapshot
{
    /// <summary>Creates a snapshot.</summary>
    public EcSnapshot(FanLevel control, FanLevel? secondFanControl, int fanRpm, IReadOnlyList<TemperatureReading> temperatures)
    {
        Control = control;
        SecondFanControl = secondFanControl;
        FanRpm = fanRpm;
        Temperatures = temperatures;
    }

    /// <summary>Raw fan control byte (register 0x2F).</summary>
    public FanLevel Control { get; }

    /// <summary>
    /// Level mirrored on the second fan, on machines that have one. Single-fan machines report
    /// <c>null</c>; TPFC reads both unconditionally (fancontrol/fanstuff.cpp:647-692).
    /// </summary>
    public FanLevel? SecondFanControl { get; }

    /// <summary>Fan 1 speed in RPM, 0 when the word reads implausible (fanstuff.cpp:129-131).</summary>
    public int FanRpm { get; }

    /// <summary>All 12 sensors in TPFC order.</summary>
    public IReadOnlyList<TemperatureReading> Temperatures { get; }

    /// <summary>True when the BIOS currently owns the fan.</summary>
    public bool BiosOwnsFan => Control.IsBiosAuto;

    /// <summary>
    /// Highest valid sensor reading, i.e. TPFC's <c>MaxTemp</c> (fancontrol/fanstuff.cpp:56-82).
    /// Null when no sensor reported anything usable.
    /// </summary>
    public int? MaxTemperature
    {
        get
        {
            int? max = null;
            foreach (var reading in Temperatures)
            {
                if (!reading.IsValid) continue;
                if (max is null || reading.Celsius > max) max = reading.Celsius;
            }
            return max;
        }
    }

    /// <summary>The CPU sensor reading, when valid (register 0x78).</summary>
    public int? CpuTemperature
    {
        get
        {
            foreach (var reading in Temperatures)
            {
                if (reading.Register == EcSensors.Cpu.Register && reading.IsValid)
                    return reading.Celsius;
            }
            return null;
        }
    }

    /// <inheritdoc />
    public override string ToString() =>
        $"{Control} {FanRpm} rpm max={MaxTemperature?.ToString() ?? "n/a"}";
}
