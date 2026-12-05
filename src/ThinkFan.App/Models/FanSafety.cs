namespace ThinkFan.App.Models;

/// <summary>
/// The service's safety policy as the UI must describe it. The real service owns the single
/// thermal guardrail: at <see cref="ThresholdC"/> it stops writing, hands the fan back to firmware
/// until temperatures cool below <see cref="ThresholdC"/> - <see cref="RecoveryHysteresisC"/>.
/// The app cannot arm, disarm or raise it.
/// </summary>
public static class FanSafety
{
    /// <summary>At or above this hottest-sensor temperature the service hands the fan back to firmware.</summary>
    public const double ThresholdC = 105.0;

    /// <summary>Cooldown margin below <see cref="ThresholdC"/> before automatic mode recovery resumes.</summary>
    public const double RecoveryHysteresisC = 5.0;

    /// <summary>Display string for the threshold, e.g. "105 °C".</summary>
    public static string ThresholdLabel => $"{ThresholdC:0} °C";

    /// <summary>One-line explanation used in cards and settings.</summary>
    public static string Description => $"Firmware at {ThresholdC:0} °C";

    public static string FullDescription =>
        $"Always enforced by the ThinkFan service: at {ThresholdC:0} °C it stops controlling the fan " +
        $"and hands it back to firmware until temperatures cool below {ThresholdC - RecoveryHysteresisC:0} °C.";
}
