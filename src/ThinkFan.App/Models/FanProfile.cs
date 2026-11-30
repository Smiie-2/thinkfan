using CommunityToolkit.Mvvm.ComponentModel;
using ThinkFan.Ipc;

namespace ThinkFan.App.Models;

/// <summary>
/// A built-in fan profile backed by a multi-point % curve and downward hysteresis.
/// The service translates the curve to ThinkPad EC levels 0–7 and Disengaged (0x40).
/// </summary>
public sealed class FanProfile : ObservableObject
{
    public const int MinThresholdC = 45;
    public const int MaxThresholdC = 75;

    private IReadOnlyList<CurvePoint> _curve = [];
    private int _hysteresisC = 2;

    public required string Id { get; init; }

    public required string Name { get; init; }

    public required string Description { get; init; }

    public IReadOnlyList<CurvePoint> Curve
    {
        get => _curve;
        set
        {
            if (SetProperty(ref _curve, value))
            {
                OnPropertyChanged(nameof(PointsLabel));
                OnPropertyChanged(nameof(HysteresisLabel));
                OnPropertyChanged(nameof(ThresholdC));
                OnPropertyChanged(nameof(ThresholdLabel));
            }
        }
    }

    public int HysteresisC
    {
        get => _hysteresisC;
        set
        {
            var clamped = Math.Clamp(value, FanCurvePolicy.MinHysteresisC, FanCurvePolicy.MaxHysteresisC);
            if (SetProperty(ref _hysteresisC, clamped))
            {
                OnPropertyChanged(nameof(HysteresisLabel));
            }
        }
    }

    /// <summary>Representative boost temperature (first point reaching level 5+, or midpoint) for compatibility.</summary>
    public int ThresholdC
    {
        get
        {
            var boost = _curve.FirstOrDefault(p => p.EcLevel >= FanLevels.High);
            return boost is not null ? (int)Math.Round(boost.TempC) : 56;
        }
    }

    public string ModeLabel => "Smart";

    public string HysteresisLabel => $"{_hysteresisC} °C";

    public string ThresholdLabel => $"Boosts at {ThresholdC} °C";

    public string PointsLabel
    {
        get
        {
            if (_curve.Count == 0)
            {
                return "No points";
            }

            var minLvl = _curve[0].EcLevel;
            var maxLvl = _curve[^1].EcLevel;
            return $"{_curve.Count} pts · {FanLevels.ShortLabel(minLvl)}–{FanLevels.ShortLabel(maxLvl)}";
        }
    }

    public FanProfile WithCurve(FanCurveDto dto) => new()
    {
        Id = Id,
        Name = Name,
        Description = Description,
        Curve = dto.Points.Select(CurvePoint.FromDto).ToList(),
        HysteresisC = dto.HysteresisC,
    };

    /// <summary>Defaults match the service's shipped curves.</summary>
    public static IEnumerable<FanProfile> CreateDefaults()
    {
        yield return new FanProfile
        {
            Id = "silent",
            Name = "Silent",
            Description = "Lowest noise. Starts fan gently around 55 °C and ramps late.",
            Curve = FanCurvePolicy.Defaults["silent"].Points.Select(CurvePoint.FromDto).ToList(),
            HysteresisC = FanCurvePolicy.Defaults["silent"].HysteresisC,
        };
        yield return new FanProfile
        {
            Id = "balanced",
            Name = "Balanced",
            Description = "Everyday profile. Smooth ramp across EC levels 1–7 to Disengaged.",
            Curve = FanCurvePolicy.Defaults["balanced"].Points.Select(CurvePoint.FromDto).ToList(),
            HysteresisC = FanCurvePolicy.Defaults["balanced"].HysteresisC,
        };
        yield return new FanProfile
        {
            Id = "performance",
            Name = "Performance",
            Description = "Answers heat early. Ramps to full speed by 75 °C.",
            Curve = FanCurvePolicy.Defaults["performance"].Points.Select(CurvePoint.FromDto).ToList(),
            HysteresisC = FanCurvePolicy.Defaults["performance"].HysteresisC,
        };
    }
}
