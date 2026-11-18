using ThinkFan.App.Models;

namespace ThinkFan.App.Models;

/// <summary>A named fan curve + mode bundle the user can switch between.</summary>
public sealed class FanProfile
{
    public required string Id { get; init; }

    public required string Name { get; set; }

    public string Description { get; set; } = string.Empty;

    public ControlMode PreferredMode { get; set; } = ControlMode.Smart;

    public bool IsBuiltIn { get; init; }

    public FanCurve Curve { get; } = new();

    public string ModeLabel => PreferredMode switch
    {
        ControlMode.Bios => "BIOS",
        ControlMode.Smart => "Smart",
        _ => "Manual",
    };

    public string PointsLabel => Curve.Points.Count == 0
        ? "empty curve"
        : $"{Curve.Points.Count} points · {Curve.Points[0].TempC:0}–{Curve.Points[^1].TempC:0} °C";

    public FanProfile Duplicate(string newId, string newName)
    {
        var copy = new FanProfile
        {
            Id = newId,
            Name = newName,
            Description = Description,
            PreferredMode = PreferredMode,
            IsBuiltIn = false,
        };
        copy.Curve.Replace(Curve.Points.Select(p => p.Clone()));
        return copy;
    }

    public static IEnumerable<FanProfile> CreateDefaults()
    {
        yield return Make("silent", "Silent", "Favours quiet operation. The fan stays low until things get warm.", ControlMode.Smart,
            (45, 0), (55, 1), (62, 2), (70, 3), (78, 5), (88, 7));

        yield return Make("balanced", "Balanced", "Everyday profile. Steady ramp that keeps thermals comfortable.", ControlMode.Smart,
            (40, 0), (48, 1), (56, 2), (64, 3), (72, 4), (80, 5), (88, 7));

        yield return Make("performance", "Performance", "Answers heat early. Audible under sustained load.", ControlMode.Smart,
            (35, 1), (45, 3), (55, 4), (65, 5), (75, 6), (85, 7));

        yield return Make("custom", "Custom", "Your own curve. Drag the points on the Fan curves page.", ControlMode.Smart,
            (40, 0), (50, 1), (60, 2), (70, 3), (80, 5), (90, 7));
    }

    private static FanProfile Make(
        string id,
        string name,
        string description,
        ControlMode mode,
        params (double Temp, int Level)[] points)
    {
        var p = new FanProfile
        {
            Id = id,
            Name = name,
            Description = description,
            PreferredMode = mode,
            IsBuiltIn = true,
        };
        p.Curve.Replace(points.Select(x => new CurvePoint(x.Temp, x.Level)));
        return p;
    }
}
