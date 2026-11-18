namespace ThinkFan.App.Models;

/// <summary>A single point on a fan curve: at <see cref="TempC"/> and above, use <see cref="Level"/>.</summary>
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
        _level = Math.Clamp(level, FanLevels.Min, FanLevels.Max);
    }

    /// <summary>Sensor temperature in °C.</summary>
    public double TempC
    {
        get => _tempC;
        set => _tempC = Math.Clamp(value, FanCurve.MinTempC, FanCurve.MaxTempC);
    }

    /// <summary>Fan level 0-7.</summary>
    public int Level
    {
        get => _level;
        set => _level = Math.Clamp(value, FanLevels.Min, FanLevels.Max);
    }

    public CurvePoint Clone() => new(_tempC, _level);
}

/// <summary>
/// An ordered set of curve points. This is the App-side simulation model; once ThinkFan.Core
/// lands its curve engine, this type is replaced by a thin projection of Core's curve.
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

    /// <summary>Evaluate with step interpolation (levels are discrete, so no linear blend).</summary>
    public int LevelAt(double tempC)
    {
        if (_points.Count == 0)
        {
            return FanLevels.Min;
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
