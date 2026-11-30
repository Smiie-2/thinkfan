using CommunityToolkit.Mvvm.ComponentModel;
using ThinkFan.Ipc;

namespace ThinkFan.App.Models;

/// <summary>
/// A single breakpoint on a user-authored percentage fan curve: (TempC, Percent).
/// Translated to discrete ThinkPad EC levels (0–7 or Disengaged 0x40) via <see cref="FanCurvePolicy"/>.
/// </summary>
public sealed class CurvePoint : ObservableObject
{
    private double _tempC;
    private double _percent;

    public CurvePoint()
    {
    }

    public CurvePoint(double tempC, double percent)
    {
        _tempC = Math.Clamp(Math.Round(tempC, 1), FanCurve.MinTempC, FanCurve.MaxTempC);
        _percent = Math.Clamp(Math.Round(percent, 1), 0.0, 100.0);
    }

    /// <summary>Sensor temperature in °C (20–120).</summary>
    public double TempC
    {
        get => _tempC;
        set
        {
            var clamped = Math.Clamp(Math.Round(value, 1), FanCurve.MinTempC, FanCurve.MaxTempC);
            if (SetProperty(ref _tempC, clamped))
            {
                OnPropertyChanged(nameof(TempLabel));
            }
        }
    }

    /// <summary>Target fan speed in percent (0–100).</summary>
    public double Percent
    {
        get => _percent;
        set
        {
            var clamped = Math.Clamp(Math.Round(value, 1), 0.0, 100.0);
            if (SetProperty(ref _percent, clamped))
            {
                OnPropertyChanged(nameof(PercentLabel));
                OnPropertyChanged(nameof(EcLevel));
                OnPropertyChanged(nameof(LevelLabel));
                OnPropertyChanged(nameof(DetailLabel));
            }
        }
    }

    /// <summary>Translated ThinkPad EC level byte (0–7 or 0x40).</summary>
    public int EcLevel => FanCurvePolicy.PercentToEcLevel(_percent);

    public string TempLabel => $"{_tempC:0.#} °C";

    public string PercentLabel => $"{_percent:0.#} %";

    public string LevelLabel => FanLevels.ShortLabel(EcLevel);

    public string DetailLabel => $"{_percent:0.#}% → {FanLevels.ShortLabel(EcLevel)}";

    public CurvePoint Clone() => new(_tempC, _percent);

    public CurvePointDto ToDto() => new(_tempC, _percent);

    public static CurvePoint FromDto(CurvePointDto dto) => new(dto.TempC, dto.Percent);
}

/// <summary>
/// Piecewise-linear percentage fan curve translated to EC levels 0–7 and Disengaged (0x40).
/// </summary>
public sealed class FanCurve
{
    public const double MinTempC = FanCurvePolicy.MinTempC;
    public const double MaxTempC = FanCurvePolicy.MaxTempC;

    private readonly List<CurvePoint> _points = [];

    public IReadOnlyList<CurvePoint> Points => _points;

    public void Replace(IEnumerable<CurvePoint> points)
    {
        _points.Clear();
        _points.AddRange(points.OrderBy(p => p.TempC));
    }

    public double PercentAt(double tempC) =>
        FanCurvePolicy.EvaluatePercent(_points.Select(p => p.ToDto()).ToArray(), tempC);

    public int LevelAt(double tempC) =>
        FanCurvePolicy.PercentToEcLevel(PercentAt(tempC));
}
