namespace ThinkFan.App.Models;

/// <summary>Who currently owns the fan. Mirrors the service; nothing is assumed before the first frame.</summary>
public enum ControlOwner
{
    /// <summary>No live telemetry yet, or the service is not connected.</summary>
    Unknown,
    /// <summary>EC firmware is driving the fan (0x80 read back).</summary>
    Bios,
    /// <summary>ThinkFan is driving the fan.</summary>
    ThinkFan,
    /// <summary>The service stopped writing and firmware has the fan after a thermal/safety stop.</summary>
    Failsafe,
}

/// <summary>Operating mode selected by the user. Mirrors the service's <c>FanMode</c>.</summary>
public enum ControlMode
{
    /// <summary>Hand the fan back to the BIOS/EC. Read-only monitoring.</summary>
    Bios,
    /// <summary>ThinkFan drives the fan from the active profile's boost threshold.</summary>
    Smart,
    /// <summary>Hold a fixed level chosen by the user.</summary>
    Manual,
}

/// <summary>
/// ThinkPad fan levels. The service's EC allowlist accepts only levels 2 and 5 in manual mode and
/// only writes {2, 5, 0x80}, so this build never offers anything else.
/// </summary>
public static class FanLevels
{
    /// <summary>Highest EC level the grid draws; this build never writes it.</summary>
    public const int Max = 7;

    public const int Low = 2;

    public const int High = 5;

    /// <summary>The only levels the UI may draw or request.</summary>
    public static readonly int[] Supported = [Low, High];

    public static string Describe(int level) => level switch
    {
        Low => "Level 2 · quiet",
        High => "Level 5 · audible",
        _ => $"Level {level} (not supported by this build)",
    };
}
