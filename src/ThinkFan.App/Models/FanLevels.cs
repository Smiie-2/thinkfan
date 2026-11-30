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
    /// <summary>Fan ownership is external or unconfirmed; treat as a warning, not BIOS hand-back.</summary>
    External,
}

/// <summary>Operating mode selected by the user. Mirrors the service's <c>FanMode</c>.</summary>
public enum ControlMode
{
    /// <summary>Hand the fan back to the BIOS/EC. Read-only monitoring.</summary>
    Bios,
    /// <summary>ThinkFan drives the fan from the active profile's translated curve.</summary>
    Smart,
    /// <summary>Hold a fixed level chosen by the user.</summary>
    Manual,
}

/// <summary>
/// ThinkPad fan levels supported by the backend: normal levels 0–7 and Disengaged (0x40 = 64).
/// BIOS auto (0x80) is reserved for firmware hand-back.
/// </summary>
public static class FanLevels
{
    public const int Off = 0;
    public const int Low = 2;
    public const int High = 5;
    public const int Max = 7;
    public const int Disengaged = 0x40;

    /// <summary>All 9 controllable backend levels in ascending order.</summary>
    public static readonly int[] Supported = [0, 1, 2, 3, 4, 5, 6, 7, Disengaged];

    public static bool IsSupported(int level) => level is (>= 0 and <= 7) or Disengaged;

    /// <summary>0..7 for normal levels, 8 for Disengaged (0x40).</summary>
    public static int SlotIndex(int level) => level == Disengaged ? 8 : Math.Clamp(level, 0, 7);

    public static string ShortLabel(int level) => level == Disengaged ? "DIS" : $"L{level}";

    public static string DisplayLabel(int level) =>
        level == Disengaged ? "Disengaged" : $"Level {level}";

    public static string WordFor(int level) => level switch
    {
        0 => "off",
        1 => "whisper",
        2 => "quiet",
        3 => "low",
        4 => "moderate",
        5 => "audible",
        6 => "strong",
        7 => "maximum",
        Disengaged => "0x40 · max",
        _ => "—",
    };

    public static string Describe(int level) => level switch
    {
        0 => "Level 0 · off",
        1 => "Level 1 · whisper",
        2 => "Level 2 · quiet",
        3 => "Level 3 · low",
        4 => "Level 4 · moderate",
        5 => "Level 5 · audible",
        6 => "Level 6 · strong",
        7 => "Level 7 · maximum",
        Disengaged => "Disengaged · 0x40 max",
        _ => $"Level {level} (unsupported)",
    };
}
