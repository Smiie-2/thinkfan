using ThinkFan.Core.Ec;

namespace ThinkFan.Core.Curves;

/// <summary>
/// One temperature/fan-level pair with its hysteresis band, i.e. a TPFanControl.ini
/// <c>Level=temp fan hystUp hystDown</c> line.
/// </summary>
/// <remarks>
/// Field order and meaning are taken from TPFanControl.ini:261-264
/// ("<c>Level=temp fan hystUp hystDown</c> ... No hysteresis when temp rises, but 5c when cooling
/// before switching to this level. Fan will not switch to this level until 55c" for
/// <c>Level=60 0 0 5</c>) and parsed the same way at TPFanCtrl2 2.3.3
/// fancontrol/misc.cpp:144-150.
/// </remarks>
public sealed record CurvePoint
{
    /// <summary>Temperature this step starts at, °C.</summary>
    public double TemperatureC { get; init; }

    /// <summary>Fan level applied at or above <see cref="TemperatureC"/>.</summary>
    [System.Text.Json.Serialization.JsonConverter(typeof(Serialization.FanLevelJsonConverter))]
    public FanLevel Level { get; init; }

    /// <summary>
    /// Extra degrees needed <i>above</i> <see cref="TemperatureC"/> before switching up into this
    /// step. TPFC's <c>hystUp</c> (fancontrol/fanstuff.cpp:395).
    /// </summary>
    public double HysteresisUpC { get; init; }

    /// <summary>
    /// Degrees the temperature must fall <i>below</i> <see cref="TemperatureC"/> before leaving
    /// this step downwards. TPFC's <c>hystDown</c> (fancontrol/fanstuff.cpp:391).
    /// </summary>
    public double HysteresisDownC { get; init; }

    /// <summary>Creates a point.</summary>
    public CurvePoint() { }

    /// <summary>Creates a point.</summary>
    public CurvePoint(double temperatureC, FanLevel level, double hysteresisUpC = 0, double hysteresisDownC = 0)
    {
        TemperatureC = temperatureC;
        Level = level;
        HysteresisUpC = hysteresisUpC;
        HysteresisDownC = hysteresisDownC;
    }
}
