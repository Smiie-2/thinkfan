using ThinkFan.Core.Curves;
using ThinkFan.Core.Ec;

namespace ThinkFan.Core.Profiles;

/// <summary>
/// The three built-in profiles plus a factory for user-defined ones.
/// </summary>
/// <remarks>
/// Temperature breakpoints follow TPFanControl.ini's shipped "Smart Mode 1" list — 50/60/70/80/90 °C
/// with levels 0/1/2/4/7 (TPFanControl.ini:271-275) — because that list is the shape ThinkPad
/// users already tuned for. The profiles differ in where the fan starts and how early it reaches
/// full speed, not in the register protocol.
/// </remarks>
public static class ProfileLibrary
{
    /// <summary>Quietest: the fan stays off until 55 °C and only reaches level 7 at 92 °C.</summary>
    public static FanProfile Silent => new()
    {
        Id = "silent",
        DisplayName = "Silent",
        IsBuiltIn = true,
        Points = new[]
        {
            new CurvePoint(0, FanLevel.Off),
            new CurvePoint(55, FanLevel.Off),
            new CurvePoint(62, FanLevel.Level1, hysteresisDownC: 3),
            new CurvePoint(70, FanLevel.Level2, hysteresisDownC: 3),
            new CurvePoint(78, FanLevel.Level4, hysteresisUpC: 2, hysteresisDownC: 3),
            new CurvePoint(88, FanLevel.Level6, hysteresisUpC: 2),
            new CurvePoint(92, FanLevel.Level7, hysteresisUpC: 1),
        },
    };

    /// <summary>Default: TPFC's shipped Smart Mode 1 steps with light hysteresis.</summary>
    public static FanProfile Balanced => new()
    {
        Id = "balanced",
        DisplayName = "Balanced",
        IsBuiltIn = true,
        Points = new[]
        {
            new CurvePoint(0, FanLevel.Off),
            new CurvePoint(50, FanLevel.Off),
            new CurvePoint(60, FanLevel.Level1, hysteresisDownC: 3),
            new CurvePoint(70, FanLevel.Level2, hysteresisDownC: 3),
            new CurvePoint(80, FanLevel.Level4, hysteresisUpC: 2, hysteresisDownC: 3),
            new CurvePoint(88, FanLevel.Level7, hysteresisUpC: 2),
        },
    };

    /// <summary>Coolest: fan on from 40 °C, level 7 from 78 °C, never off.</summary>
    public static FanProfile Performance => new()
    {
        Id = "performance",
        DisplayName = "Performance",
        IsBuiltIn = true,
        Floor = FanLevel.Level1,
        Points = new[]
        {
            new CurvePoint(0, FanLevel.Level1),
            new CurvePoint(40, FanLevel.Level1, hysteresisDownC: 2),
            new CurvePoint(50, FanLevel.Level2, hysteresisDownC: 3),
            new CurvePoint(60, FanLevel.Level3, hysteresisDownC: 3),
            new CurvePoint(70, FanLevel.Level5, hysteresisUpC: 1, hysteresisDownC: 2),
            new CurvePoint(78, FanLevel.Level7, hysteresisUpC: 1),
        },
    };

    /// <summary>All built-ins in the order the UI shows them.</summary>
    public static IReadOnlyList<FanProfile> BuiltIn { get; } = new[] { Silent, Balanced, Performance };

    /// <summary>Looks a built-in profile up by id (case-insensitive).</summary>
    public static FanProfile? FindBuiltIn(string id) =>
        BuiltIn.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Creates a user profile from raw points, clamped into the allowed level range.</summary>
    /// <param name="id">Stable id.</param>
    /// <param name="displayName">Display name.</param>
    /// <param name="points">Curve points.</param>
    public static FanProfile CreateCustom(string id, string displayName, IEnumerable<CurvePoint> points)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);

        var profile = new FanProfile
        {
            Id = id,
            DisplayName = displayName,
            IsBuiltIn = false,
            Points = points?.ToArray() ?? throw new ArgumentNullException(nameof(points)),
        };

        profile.Validate();
        return profile;
    }

    /// <summary>
    /// Builds a profile from TPFanControl.ini-style steps: <c>Level=temp fan hystUp hystDown</c>
    /// (TPFanControl.ini:261-275). Level 128 in an ini means "hand to BIOS" and is rejected, since
    /// a curve step cannot express a mode change.
    /// </summary>
    public static FanProfile FromIniLevels(string id, string displayName, IEnumerable<(int Temp, int Fan, int HystUp, int HystDown)> levels)
    {
        var points = new List<CurvePoint>();
        foreach (var (temp, fan, hystUp, hystDown) in levels)
        {
            var level = FanLevel.Parse(fan);
            if (level.IsBiosAuto)
                throw new CurveValidationException(
                    $"Level={temp} {fan}: fan speed 128 means BIOS control, which a curve step cannot express.");

            points.Add(new CurvePoint(temp, level, hystUp, hystDown));
        }

        return CreateCustom(id, displayName, points);
    }
}
