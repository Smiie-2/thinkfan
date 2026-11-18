using ThinkFan.Core.Ec;

namespace ThinkFan.Core.Simulation;

/// <summary>
/// A single-fan ThinkPad-like thermal plant: CPU temperature rises with load, the fan removes
/// heat once it spins up, and the BIOS runs its own temperature curve whenever nobody else owns
/// the fan.
/// </summary>
/// <remarks>
/// <para>
/// This is a deliberately small lumped-capacitance model, not a thermal simulation of the real
/// machine: <c>dT/dt = (load * heatPerLoad - (passive + fan * rpm/8000) * (T - ambient)) / inertia</c>.
/// Defaults are tuned so that the E14-class behaviour is reproduced qualitatively (idle ~35 °C,
/// sustained full load settles in the 70s at level 4-5, and stays under 90 °C while the fan runs),
/// which is all the curve engine needs to be exercised.
/// </para>
/// <para>
/// The model never touches hardware and never reads the clock: callers drive it with
/// <see cref="Advance"/>, so tests are deterministic.
/// </para>
/// </remarks>
public sealed class ThermalPlant
{
    private readonly object _sync = new();
    private double _temperature = 34;
    private double _rpm;

    /// <summary>Ambient (chassis intake) temperature.</summary>
    public double AmbientC { get; set; } = 25;

    /// <summary>Current CPU temperature in °C.</summary>
    public double CpuTemperatureC
    {
        get { lock (_sync) return _temperature; }
    }

    /// <summary>Current measured fan speed in RPM.</summary>
    public double FanRpm
    {
        get { lock (_sync) return _rpm; }
    }

    /// <summary>Simulated CPU load, 0..100 %.</summary>
    public int CpuLoadPercent { get; set; }

    /// <summary>Heat input at 100 % load that the body would gain with zero dissipation, °C/s.</summary>
    public double HeatPerLoadSecond { get; set; } = 0.95;

    /// <summary>Passive (fan-off) dissipation coefficient, 1/s.</summary>
    public double PassiveDissipation { get; set; } = 0.012;

    /// <summary>Extra dissipation coefficient with the fan at 8000 RPM, 1/s.</summary>
    public double FanDissipationAt8000Rpm { get; set; } = 0.022;

    /// <summary>Lumped thermal inertia; higher = slower temperature movement.</summary>
    public double Inertia { get; set; } = 14;

    /// <summary>Fan spin-up/down time constant.</summary>
    public TimeSpan FanTimeConstant { get; set; } = TimeSpan.FromSeconds(1.6);

    /// <summary>RPM produced by a normal level 0..7.</summary>
    public static int RpmForLevel(FanLevel level) => level.Value switch
    {
        0 => 0,
        1 => 1400,
        2 => 2000,
        3 => 2600,
        4 => 3200,
        5 => 3800,
        6 => 4400,
        7 => 5100,
        _ => 0,
    };

    /// <summary>
    /// Level the simulated BIOS picks for a temperature: 0 below 45 °C, ramping to level 7 at
    /// 85 °C. This is what runs whenever the control byte is 0x80.
    /// </summary>
    public static FanLevel BiosLevelFor(double temperatureC)
    {
        if (temperatureC < 45) return FanLevel.Off;
        var t = Math.Clamp((temperatureC - 45) / (85 - 45), 0, 1);
        return FanLevel.FromIndex((int)Math.Round(t * EcRegisters.MaxNormalLevel));
    }

    /// <summary>Advances the model by <paramref name="elapsed"/> with the given control byte in effect.</summary>
    /// <param name="elapsed">Simulated elapsed time.</param>
    /// <param name="controlByte">Value of EC register 0x2F.</param>
    public void Advance(TimeSpan elapsed, byte controlByte)
    {
        var dt = elapsed.TotalSeconds;
        if (dt <= 0) return;

        lock (_sync)
        {
            var control = FanLevel.FromRaw(controlByte);

            var targetLevel = control.IsBiosAuto
                ? BiosLevelFor(_temperature)
                : control.IsFullSpeed
                    ? FanLevel.Level7
                    : control;

            var targetRpm = RpmForLevel(targetLevel) * (control.IsFullSpeed ? 1.25 : 1.0);

            var tau = FanTimeConstant.TotalSeconds;
            _rpm += (targetRpm - _rpm) * (1 - Math.Exp(-dt / Math.Max(tau, 1e-6)));

            var load = Math.Clamp(CpuLoadPercent, 0, 100) / 100.0;
            var dissipation = PassiveDissipation + FanDissipationAt8000Rpm * (_rpm / 8000.0);
            var heat = load * HeatPerLoadSecond;
            var delta = (heat - dissipation * (_temperature - AmbientC)) / Math.Max(Inertia, 1e-6) * dt;

            _temperature = Math.Clamp(_temperature + delta, AmbientC - 5, 115);
        }
    }
}
