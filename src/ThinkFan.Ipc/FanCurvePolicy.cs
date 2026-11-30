namespace ThinkFan.Ipc;

/// <summary>One point on a percentage-based fan curve.</summary>
public sealed record CurvePointDto(double TempC, double Percent);

/// <summary>Piecewise-linear percentage fan curve plus downward hysteresis, translated to EC levels 0–7 or Disengaged (0x40).</summary>
public sealed record FanCurveDto(IReadOnlyList<CurvePointDto> Points, int HysteresisC = 2);

/// <summary>
/// Shared validation and translation between user-authored smooth % curves and the discrete
/// ThinkPad EC fan levels: 0–7 and Disengaged (0x40 = 64). BIOS Auto (0x80 = 128) is reserved for hand-back.
/// </summary>
public static class FanCurvePolicy
{
    public const int DisengagedRaw = 0x40;
    public const int BiosAutoRaw = 0x80;

    public const double MinTempC = 20.0;
    public const double MaxTempC = 120.0;
    public const double MinPointSpacingC = 0.5;
    public const int MinHysteresisC = 0;
    public const int MaxHysteresisC = 10;
    public const int MinPoints = 2;
    public const int MaxPoints = 20;

    public static bool IsSupportedManualLevel(int raw) => raw is (>= 0 and <= 7) or DisengagedRaw;

    public static int Rank(int raw) => raw == DisengagedRaw ? 8 : Math.Clamp(raw, 0, 7);

    /// <summary>Maps 0..100 % cleanly across the 9 EC states (0–7 and Disengaged 0x40).</summary>
    public static int PercentToEcLevel(double percent)
    {
        if (double.IsNaN(percent) || double.IsInfinity(percent))
        {
            return 0;
        }

        var clamped = Math.Clamp(percent, 0.0, 100.0);
        var slot = (int)Math.Round(clamped / 100.0 * 8.0, MidpointRounding.AwayFromZero);
        return slot >= 8 ? DisengagedRaw : slot;
    }

    public static double EcLevelToPercent(int raw) =>
        raw == DisengagedRaw ? 100.0 : Math.Clamp(raw, 0, 7) * 12.5;

    public static double EvaluatePercent(IReadOnlyList<CurvePointDto> points, double tempC)
    {
        if (points.Count == 0)
        {
            return 0.0;
        }

        if (tempC <= points[0].TempC)
        {
            return Math.Clamp(points[0].Percent, 0.0, 100.0);
        }

        if (tempC >= points[^1].TempC)
        {
            return Math.Clamp(points[^1].Percent, 0.0, 100.0);
        }

        for (var i = 1; i < points.Count; i++)
        {
            var a = points[i - 1];
            var b = points[i];
            if (tempC <= b.TempC)
            {
                var span = b.TempC - a.TempC;
                if (span <= 1e-6)
                {
                    return Math.Clamp(b.Percent, 0.0, 100.0);
                }

                var t = (tempC - a.TempC) / span;
                return Math.Clamp(a.Percent + ((b.Percent - a.Percent) * t), 0.0, 100.0);
            }
        }

        return Math.Clamp(points[^1].Percent, 0.0, 100.0);
    }

    /// <summary>
    /// Evaluates a % curve at <paramref name="tempC"/> and translates it to a discrete EC byte (0–7 or 0x40),
    /// applying downward hysteresis so the fan spools up immediately on heat and waits before stepping down.
    /// </summary>
    public static int EvaluateEcLevel(FanCurveDto curve, double tempC, int? currentLevelRaw)
    {
        var target = PercentToEcLevel(EvaluatePercent(curve.Points, tempC));
        if (currentLevelRaw is not { } current || curve.HysteresisC <= 0 || Rank(target) >= Rank(current))
        {
            return target;
        }

        var held = PercentToEcLevel(EvaluatePercent(curve.Points, tempC + curve.HysteresisC));
        return Rank(held) >= Rank(target) ? held : target;
    }

    public static bool Validate(string profileId, FanCurveDto? curve, out string? error)
    {
        if (!BoostThresholdPolicy.IsKnownProfile(profileId))
        {
            error = "Use Silent, Balanced, or Performance.";
            return false;
        }

        if (curve is null || curve.Points is null)
        {
            error = "Curve payload is missing.";
            return false;
        }

        if (curve.HysteresisC is < MinHysteresisC or > MaxHysteresisC)
        {
            error = $"Hysteresis must be {MinHysteresisC}–{MaxHysteresisC} °C.";
            return false;
        }

        if (curve.Points.Count is < MinPoints or > MaxPoints)
        {
            error = $"Curve must contain between {MinPoints} and {MaxPoints} points.";
            return false;
        }

        for (var i = 0; i < curve.Points.Count; i++)
        {
            var pt = curve.Points[i];
            if (!double.IsFinite(pt.TempC) || pt.TempC is < MinTempC or > MaxTempC)
            {
                error = $"Point temperature must be {MinTempC:0}–{MaxTempC:0} °C.";
                return false;
            }

            if (!double.IsFinite(pt.Percent) || pt.Percent is < 0.0 or > 100.0)
            {
                error = "Point speed must be 0–100 %.";
                return false;
            }

            if (i > 0 && pt.TempC < curve.Points[i - 1].TempC + MinPointSpacingC)
            {
                error = $"Curve point temperatures must increase by at least {MinPointSpacingC:0.#} °C.";
                return false;
            }
        }

        error = null;
        return true;
    }

    public static FanCurveDto Clone(FanCurveDto curve) =>
        new(curve.Points.Select(p => new CurvePointDto(Math.Round(p.TempC, 1), Math.Round(p.Percent, 1))).ToArray(),
            curve.HysteresisC);

    public static readonly IReadOnlyDictionary<string, FanCurveDto> Defaults = new Dictionary<string, FanCurveDto>
    {
        ["silent"] = new([
            new(40, 0),
            new(55, 13),
            new(65, 25),
            new(75, 50),
            new(82, 75),
            new(85, 100),
        ], HysteresisC: 3),
        ["balanced"] = new([
            new(35, 13),
            new(50, 25),
            new(60, 50),
            new(70, 65),
            new(78, 88),
            new(84, 100),
        ], HysteresisC: 2),
        ["performance"] = new([
            new(35, 25),
            new(45, 45),
            new(55, 65),
            new(65, 82),
            new(75, 100),
        ], HysteresisC: 2),
    };
}
