using ThinkFan.Core.Ec;

namespace ThinkFan.Core.Curves;

/// <summary>A curve that cannot be used for control (bad ordering, empty, out of range).</summary>
public sealed class CurveValidationException : Exception
{
    /// <summary>Creates the exception.</summary>
    public CurveValidationException(string message) : base(message) { }
}

/// <summary>
/// An immutable, validated temperature-to-fan-level curve.
/// </summary>
/// <remarks>
/// Shape follows TPFanControl.ini's <c>Level=</c> list (TPFanControl.ini:219-275): steps sorted by
/// ascending temperature, the first one normally level 0 ("the turn off temperature"), and
/// non-decreasing levels as temperature rises.
/// </remarks>
public sealed class FanCurve
{
    private readonly CurvePoint[] _points;

    /// <summary>Creates a curve from points, validating them.</summary>
    /// <exception cref="CurveValidationException">The points are empty, unsorted, out of range or non-monotonic.</exception>
    public FanCurve(IEnumerable<CurvePoint> points, string? name = null)
    {
        if (points is null) throw new ArgumentNullException(nameof(points));

        _points = points.OrderBy(p => p.TemperatureC).ToArray();
        Name = name;

        if (_points.Length == 0)
            throw new CurveValidationException("A curve needs at least one point.");

        var previous = _points[0];
        ValidatePoint(previous, 0);

        for (var i = 1; i < _points.Length; i++)
        {
            var point = _points[i];
            ValidatePoint(point, i);

            if (point.TemperatureC <= previous.TemperatureC)
                throw new CurveValidationException(
                    $"Curve point {i} ({point.TemperatureC:0.#} °C) must be hotter than point {i - 1} ({previous.TemperatureC:0.#} °C).");

            if (point.Level < previous.Level)
                throw new CurveValidationException(
                    $"Curve point {i} drops from {previous.Level} to {point.Level}; fan levels must not decrease as temperature rises.");

            previous = point;
        }
    }

    /// <summary>Optional display name.</summary>
    public string? Name { get; }

    /// <summary>Steps in ascending temperature order.</summary>
    public IReadOnlyList<CurvePoint> Points => _points;

    /// <summary>Hottest step.</summary>
    public CurvePoint MaxPoint => _points[^1];

    /// <summary>Coolest step.</summary>
    public CurvePoint MinPoint => _points[0];

    /// <summary>Highest level in the curve.</summary>
    public FanLevel MaxLevel => _points[^1].Level;

    /// <summary>
    /// Index of the step whose temperature is at or below <paramref name="temperatureC"/>; -1 when
    /// the temperature is below the first step (fan should be off).
    /// </summary>
    public int StepIndexFor(double temperatureC)
    {
        var index = -1;
        for (var i = 0; i < _points.Length; i++)
        {
            if (temperatureC >= _points[i].TemperatureC) index = i;
            else break;
        }
        return index;
    }

    /// <summary>
    /// Level the curve asks for at a temperature with no hysteresis and no smoothing.
    /// </summary>
    public FanLevel LevelFor(double temperatureC)
    {
        var index = StepIndexFor(temperatureC);
        return index < 0 ? FanLevel.Off : _points[index].Level;
    }

    private static void ValidatePoint(CurvePoint point, int index)
    {
        if (double.IsNaN(point.TemperatureC) || point.TemperatureC is < 0 or > 120)
            throw new CurveValidationException($"Curve point {index} has an out-of-range temperature ({point.TemperatureC}).");

        if (point.HysteresisUpC < 0 || point.HysteresisDownC < 0)
            throw new CurveValidationException($"Curve point {index} has negative hysteresis.");

        if (point.HysteresisUpC > 30 || point.HysteresisDownC > 30)
            throw new CurveValidationException($"Curve point {index} has unreasonable hysteresis (>30 °C).");

        if (point.Level.IsBiosAuto)
            throw new CurveValidationException(
                $"Curve point {index} uses the BIOS pseudo-level; use the mode switch instead of a curve step.");

        if (point.Level.IsFullSpeed && point.Level != FanLevel.FullSpeed)
            throw new CurveValidationException($"Curve point {index} has an invalid level 0x{point.Level.Raw:X2}.");
    }
}
