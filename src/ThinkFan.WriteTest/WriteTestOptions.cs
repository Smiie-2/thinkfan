using ThinkFan.Core.Ec;
using ThinkFan.Core.Hardware;

namespace ThinkFan.WriteTest;

/// <summary>
/// Everything that decides what the one-shot write test does. Defaults are the numbers the SPEC
/// asks for: 20 s at level 2, 20 s at level 5, 15 s back in BIOS mode, one sample per second.
/// </summary>
public sealed record WriteTestOptions
{
    /// <summary>
    /// Knobs handed to <see cref="ThinkPadFan"/>. Single fan is the SPEC's default
    /// (<c>SingleFan = true</c>); <c>--both-fans</c> flips it and writes the level to both legs,
    /// which is TPFC 2.3.3's unconditional behaviour (fancontrol/fanstuff.cpp:431-462).
    /// </summary>
    public ThinkPadFanOptions FanOptions { get; init; } = new();

    /// <summary>Interval between samples inside a step.</summary>
    public TimeSpan SampleInterval { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Seconds each fan level is held.</summary>
    public int LevelSeconds { get; init; } = 20;

    /// <summary>Seconds the fan is left in BIOS mode (0x80) at the end.</summary>
    public int HandBackSeconds { get; init; } = 15;

    /// <summary>
    /// Preflight refuses to run when the hottest sensor (0x78..0x7C, values 1..119) is at or above
    /// this. Written as ">= 70 °C" in the SPEC.
    /// </summary>
    public double PreflightMaximumTemperatureC { get; init; } = 70;

    /// <summary>Any sample at or above this hands the fan back to the BIOS immediately.</summary>
    public double AbortTemperatureC { get; init; } = 75;

    /// <summary>Consecutive failed samples that abort the run.</summary>
    public int MaxConsecutiveReadFailures { get; init; } = 3;

    /// <summary>Minimum RPM difference (last samples of two steps) that counts as "followed".</summary>
    public int MinimumRpmDelta { get; init; } = 300;

    /// <summary>How many trailing samples of a step are averaged for the direction verdict.</summary>
    public int DirectionSampleCount { get; init; } = 5;

    /// <summary>Write attempts for the verified 0x80 hand-back (on top of ThinkPadFan's own retries).</summary>
    public int HandBackAttempts { get; init; } = 3;

    /// <summary><c>--yes</c>: skip the interactive YES confirmation (for scripted runs only).</summary>
    public bool AssumeYes { get; init; }

    /// <summary>Level held first. Level 2, per the SPEC.</summary>
    public static FanLevel FirstLevel => FanLevel.Level2;

    /// <summary>Level held second. Level 5, per the SPEC.</summary>
    public static FanLevel SecondLevel => FanLevel.Level5;
}
