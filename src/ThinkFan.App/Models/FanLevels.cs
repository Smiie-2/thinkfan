namespace ThinkFan.App.Models;

/// <summary>Who currently owns the fan. Mirrors the EC's own notion of control.</summary>
public enum ControlOwner
{
    /// <summary>EC firmware is driving the fan (0x80 written).</summary>
    Bios,
    /// <summary>ThinkFan is driving the fan.</summary>
    ThinkFan,
    /// <summary>Temperatures crossed the failsafe threshold; fan forced to max.</summary>
    Failsafe,
}

/// <summary>Operating mode selected by the user.</summary>
public enum ControlMode
{
    /// <summary>Hand the fan back to the BIOS/EC. Read-only monitoring.</summary>
    Bios,
    /// <summary>ThinkFan drives the fan from the active curve.</summary>
    Smart,
    /// <summary>User picks a fixed level with the slider.</summary>
    Manual,
}

/// <summary>ThinkPad fan levels 0-7 (0 = off, 7 = maximum).</summary>
public static class FanLevels
{
    public const int Min = 0;
    public const int Max = 7;

    /// <summary>Representative RPM per level; the simulator interpolates around these.</summary>
    public static readonly int[] RpmTable = [0, 1500, 2050, 2550, 3100, 3700, 4350, 4950];

    public static int Rpm(int level) => RpmTable[Math.Clamp(level, Min, Max)];

    public static string Describe(int level) => level switch
    {
        0 => "Off",
        1 => "Level 1 · very quiet",
        2 => "Level 2 · quiet",
        3 => "Level 3 · balanced",
        4 => "Level 4 · moderate",
        5 => "Level 5 · audible",
        6 => "Level 6 · loud",
        _ => "Level 7 · maximum",
    };
}
