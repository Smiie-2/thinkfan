namespace ThinkFan.App.Models;

/// <summary>
/// Failsafe limits. Kept in one place so the simulator, the UI copy and the curve editor
/// cannot drift apart.
/// </summary>
public static class FanSafety
{
    /// <summary>At or above this temperature the fan is forced to maximum.</summary>
    public const double ThresholdC = 105.0;

    /// <summary>
    /// Once tripped, the failsafe only releases below this temperature. The gap is deliberate:
    /// without it the fan would oscillate in and out of failsafe around the threshold.
    /// </summary>
    public const double ReleaseC = 95.0;

    /// <summary>Display string for the threshold, e.g. "105 °C".</summary>
    public static string ThresholdLabel => $"{ThresholdC:0} °C";

    /// <summary>One-line explanation used in cards and settings.</summary>
    public static string Description => $"Max at {ThresholdC:0} °C";

    public static string FullDescription =>
        $"Fan forced to maximum at {ThresholdC:0} °C, released below {ReleaseC:0} °C.";
}
