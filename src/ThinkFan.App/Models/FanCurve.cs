namespace ThinkFan.App.Models;

/// <summary>A single point on a display curve: at <see cref="TempC"/> and above, use <see cref="Level"/>.</summary>
public sealed class CurvePoint
{
    private double _tempC;
    private int _level;

    public CurvePoint()
    {
    }

    public CurvePoint(double tempC, int level)
    {
        _tempC = tempC;
        _level = level;
    }

    /// <summary>Sensor temperature in °C.</summary>
    public double TempC
    {
        get => _tempC;
        set => _tempC = Math.Clamp(value, FanCurve.MinTempC, FanCurve.MaxTempC);
    }

    /// <summary>Fan level 2 or 5 — the only levels this build writes.</summary>
    public int Level
    {
        get => _level;
        set => _level = value is FanLevels.Low or FanLevels.High ? value : FanLevels.Low;
    }

    public CurvePoint Clone() => new(_tempC, _level);
}

/// <summary>
/// An ordered set of curve points used by the editor to draw a profile. Because the service only
/// writes levels 2 and 5, the only editable dimension is where the step happens — the profile's
/// boost threshold — evaluated by <see cref="LevelAt"/>.
/// </summary>
public sealed class FanCurve
{
    public const double MinTempC = 30;
    public const double MaxTempC = 110;

    private readonly List<CurvePoint> _points = [];

    public IReadOnlyList<CurvePoint> Points => _points;

    public void Replace(IEnumerable<CurvePoint> points)
    {
        _points.Clear();
        _points.AddRange(points.OrderBy(p => p.TempC));
    }

    /// <summary>Step interpolation: 5 at or above the threshold, 2 below it.</summary>
    public int LevelAt(double tempC)
    {
        if (_points.Count == 0)
        {
            return FanLevels.Low;
        }

        var level = _points[0].Level;
        foreach (var p in _points)
        {
            if (tempC >= p.TempC)
            {
                level = p.Level;
            }
            else
            {
                break;
            }
        }

        return level;
    }
}
