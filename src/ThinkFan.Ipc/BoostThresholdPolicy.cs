namespace ThinkFan.Ipc;

/// <summary>
/// The only user-editable curve parameter. The service boosts from level 2 to level 5 when the
/// hottest EC sensor crosses a profile's threshold (dropping back 4 °C to reduce fan speed);
/// manual mode boosts at a fixed 65 °C. Levels themselves stay 2 and 5, and the 85 °C hand-back
/// to firmware is untouched, so this class can never widen the write envelope.
/// </summary>
public static class BoostThresholdPolicy
{
    /// <summary>Lowest threshold accepted, in °C.</summary>
    public const int MinC = 45;

    /// <summary>Highest threshold accepted, in °C — still 3 °C below the 48 °C performance default and far below the 85 °C safety stop.</summary>
    public const int MaxC = 75;

    /// <summary>Factory defaults, matching the service's shipped behaviour.</summary>
    public static readonly IReadOnlyDictionary<string, int> Defaults = new Dictionary<string, int>
    {
        ["silent"] = 64,
        ["balanced"] = 56,
        ["performance"] = 48,
    };

    public const int ManualBoostC = 65;

    /// <summary>Hysteresis applied downwards once a profile has boosted, in °C.</summary>
    public const int HysteresisC = 4;

    public static bool IsKnownProfile(string id) => Defaults.ContainsKey(id);

    /// <summary>True when <paramref name="value"/> is a threshold the service may accept for <paramref name="id"/>.</summary>
    public static bool IsValid(string id, int value) => IsKnownProfile(id) && value is >= MinC and <= MaxC;
}
