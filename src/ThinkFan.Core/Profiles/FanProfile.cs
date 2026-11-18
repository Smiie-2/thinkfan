using ThinkFan.Core.Curves;
using ThinkFan.Core.Ec;
using ThinkFan.Core.Serialization;

namespace ThinkFan.Core.Profiles;

/// <summary>Who owns the fan right now.</summary>
public enum FanMode
{
    /// <summary>Write 0x80 and stay out of the way: the EC/BIOS curve runs.</summary>
    Bios = 0,

    /// <summary>Follow the active profile's curve.</summary>
    Smart = 1,

    /// <summary>Hold one fixed level chosen by the user.</summary>
    Manual = 2,
}

/// <summary>
/// A named curve plus a floor/ceiling, the unit the UI's quick-switch buttons pick.
/// JSON-serialisable; levels are written as TPFanControl.ini numbers.
/// </summary>
public sealed record FanProfile
{
    /// <summary>Stable identifier ("silent", "balanced", "performance", or a user id).</summary>
    public string Id { get; init; } = "balanced";

    /// <summary>Display name.</summary>
    public string DisplayName { get; init; } = "Balanced";

    /// <summary>True for the three built-ins, which are not user-editable.</summary>
    public bool IsBuiltIn { get; init; }

    /// <summary>Curve steps in ascending temperature order.</summary>
    public IReadOnlyList<CurvePoint> Points { get; init; } = Array.Empty<CurvePoint>();

    /// <summary>Lowest level this profile may ever write (0 = allowed to stop the fan).</summary>
    [System.Text.Json.Serialization.JsonConverter(typeof(FanLevelJsonConverter))]
    public FanLevel Floor { get; init; } = FanLevel.Off;

    /// <summary>
    /// Highest level this profile may write. Defaults to level 7: level 0x40 is documented as
    /// possibly damaging (TPFanControl.ini:226-232) and is never in a shipped profile.
    /// </summary>
    [System.Text.Json.Serialization.JsonConverter(typeof(FanLevelJsonConverter))]
    public FanLevel Ceiling { get; init; } = FanLevel.Level7;

    /// <summary>Builds the immutable curve, validating the points.</summary>
    public FanCurve ToCurve() => new(Points, DisplayName);

    /// <summary>Validates the whole profile.</summary>
    public void Validate()
    {
        ToCurve();

        if (Floor > Ceiling)
            throw new CurveValidationException($"Profile '{Id}' has a floor ({Floor}) above its ceiling ({Ceiling}).");

        foreach (var point in Points)
        {
            if (point.Level < Floor || point.Level > Ceiling)
                throw new CurveValidationException(
                    $"Profile '{Id}' point at {point.TemperatureC:0.#} °C uses {point.Level}, outside its " +
                    $"floor {Floor} / ceiling {Ceiling}.");
        }
    }

    /// <summary>Profile with every level clamped into [floor, ceiling].</summary>
    public FanProfile WithClampedLevels()
    {
        var points = Points
            .Select(p => p with { Level = Clamp(p.Level) })
            .ToArray();
        return this with { Points = points };
    }

    private FanLevel Clamp(FanLevel level)
    {
        if (level < Floor) return Floor;
        if (level > Ceiling) return Ceiling;
        return level;
    }
}
