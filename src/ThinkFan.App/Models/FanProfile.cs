using ThinkFan.App.Models;

namespace ThinkFan.App.Models;

/// <summary>
/// A built-in fan profile. The service's write allowlist is levels {2, 5, 0x80}, so the only knob
/// a profile actually has is its boost threshold: at or above <see cref="ThresholdC"/> °C the fan
/// goes to level 5, below it returns to level 2 (after a 4 °C hysteresis band). This mirrors
/// <c>ThinkFan.Ipc.BoostThresholdPolicy</c>; the service re-validates every value.
/// </summary>
public sealed class FanProfile
{
    public const int MinThresholdC = 45;
    public const int MaxThresholdC = 75;

    public required string Id { get; init; }

    public required string Name { get; init; }

    public required string Description { get; init; }

    public int ThresholdC { get; set; }

    public string ModeLabel => "Smart";

    /// <summary>"Boosts at 56 °C", for cards and the profiles list.</summary>
    public string ThresholdLabel => $"Boosts at {ThresholdC} °C";

    /// <summary>Compact summary used in the profiles list ("level 2 → 5 at 56 °C").</summary>
    public string PointsLabel => $"L2 → L5 at {ThresholdC} °C";

    /// <summary>Step curve for display: level 2 from 30 °C, level 5 from the threshold onward.</summary>
    public IReadOnlyList<CurvePoint> Curve => [new(30, FanLevels.Low), new(ThresholdC, FanLevels.High)];

    public FanProfile WithThreshold(int thresholdC) => new()
    {
        Id = Id,
        Name = Name,
        Description = Description,
        ThresholdC = Math.Clamp(thresholdC, MinThresholdC, MaxThresholdC),
    };

    /// <summary>Defaults match the service's shipped thresholds.</summary>
    public static IEnumerable<FanProfile> CreateDefaults()
    {
        yield return new FanProfile
        {
            Id = "silent", Name = "Silent",
            Description = "Lowest noise. Boosts late so the fan stays quiet under light load.",
            ThresholdC = 64,
        };
        yield return new FanProfile
        {
            Id = "balanced", Name = "Balanced",
            Description = "Everyday profile. Steady, moderate response.",
            ThresholdC = 56,
        };
        yield return new FanProfile
        {
            Id = "performance", Name = "Performance",
            Description = "Answers heat early. Audible under sustained load.",
            ThresholdC = 48,
        };
    }
}
