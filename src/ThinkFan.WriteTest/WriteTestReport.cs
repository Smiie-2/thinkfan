using System.Text.Json.Serialization;

namespace ThinkFan.WriteTest;

/// <summary>One sample of the machine taken by the test loop.</summary>
/// <param name="Index">1-based sequence number within the step.</param>
/// <param name="ElapsedSeconds">Seconds since the run started.</param>
/// <param name="TimestampUtc">Wall clock of the sample.</param>
/// <param name="RequestedLevel">Level the step asked for, as a description ("Level2"), or null for the start/hand-back step.</param>
/// <param name="ControlHex">Read-back of 0x2F, as "0xNN", or null when the read failed.</param>
/// <param name="Rpm">Fan RPM, null when unreadable or implausible.</param>
/// <param name="TemperaturesC">Main sensor values 0x78..0x7F; null when that register failed.</param>
/// <param name="Errors">Per-sample read errors, if any.</param>
public sealed record WriteTestSample(
    int Index,
    double ElapsedSeconds,
    DateTimeOffset TimestampUtc,
    string? RequestedLevel,
    string? ControlHex,
    int? Rpm,
    IReadOnlyDictionary<string, int?> TemperaturesC,
    IReadOnlyList<string> Errors);

/// <summary>One phase of the test: a held level, the start state, or the BIOS hand-back.</summary>
public sealed record WriteTestStepReport(
    string Name,
    string Kind,
    string? RequestedLevel,
    string? RequestedLevelHex,
    int DurationSeconds,
    bool? WriteOk,
    string? WriteError,
    int? ReadBackControl,
    bool ReadBackMatched,
    int? RpmMin,
    int? RpmMax,
    int? TailRpmAverage,
    int? MaxTemperatureC,
    int? StartTemperatureC,
    int? EndTemperatureC,
    string ExpectedDirection,
    bool? Follows,
    string VerdictReason,
    IReadOnlyList<WriteTestSample> Samples,
    IReadOnlyList<string> Errors);

/// <summary>Machine identity, read the way Probe/Program.cs reads it.</summary>
/// <param name="Model">Win32_ComputerSystem.Model.</param>
/// <param name="BiosVersion">Win32_BIOS.SMBIOSBIOSVersion.</param>
/// <param name="Errors">WMI failures, reported rather than thrown.</param>
public sealed record MachineInfo(string? Model, string? BiosVersion, IReadOnlyList<string> Errors);

/// <summary>The document written to write-test-report.json and zipped.</summary>
public sealed record WriteTestReport
{
    /// <summary>Report format version.</summary>
    public int FormatVersion { get; init; } = 1;

    /// <summary>When the run started.</summary>
    public DateTimeOffset StartedUtc { get; init; }

    /// <summary>When the run finished (or aborted).</summary>
    public DateTimeOffset FinishedUtc { get; init; }

    /// <summary>Wall-clock length of the run.</summary>
    public double DurationSeconds { get; init; }

    /// <summary>Machine model / BIOS from WMI.</summary>
    public MachineInfo Machine { get; init; } = new(null, null, Array.Empty<string>());

    /// <summary>Transport that answered, e.g. "PawnIO:LpcACPIEC.bin:ACPI_EC_TYPE2".</summary>
    public string? Transport { get; init; }

    /// <summary>Candidates that were tried and failed, in order.</summary>
    public IReadOnlyList<string> TransportErrors { get; init; } = Array.Empty<string>();

    /// <summary>Single-fan (default) or both fans written.</summary>
    public bool SingleFan { get; init; } = true;

    /// <summary>Preflight outcome: true when every gate passed.</summary>
    public bool PreflightPassed { get; init; }

    /// <summary>Preflight refusals, when the run never started.</summary>
    public IReadOnlyList<string> PreflightFailures { get; init; } = Array.Empty<string>();

    /// <summary>0x2F as read before anything was written.</summary>
    public int? StartControl { get; init; }

    /// <summary>"BIOS"/"Level5"/"0xNN" for the start control byte.</summary>
    public string? StartControlText { get; init; }

    /// <summary>RPM before anything was written.</summary>
    public int? StartRpm { get; init; }

    /// <summary>The start state as a pseudo-step (its samples are the preflight readings).</summary>
    public WriteTestStepReport? StartState { get; init; }

    /// <summary>Every step in order: level 2, level 5, then the BIOS hand-back.</summary>
    public IReadOnlyList<WriteTestStepReport> Steps { get; init; } = Array.Empty<WriteTestStepReport>();

    /// <summary>Why the run stopped early, or null when it completed.</summary>
    public string? AbortReason { get; init; }

    /// <summary>Safety aborts, in order.</summary>
    [JsonPropertyName("safetyEvents")]
    public IReadOnlyList<string> SafetyEvents { get; init; } = Array.Empty<string>();

    /// <summary>Whether the final 0x80 write was verified by a read-back.</summary>
    public bool HandBackConfirmed { get; init; }

    /// <summary>"fan controllable", "not controllable" or "aborted: &lt;reason&gt;".</summary>
    public string OverallVerdict { get; init; } = "not controllable";

    /// <summary>Plain-language summary lines, ready to print.</summary>
    public IReadOnlyList<string> Summary { get; init; } = Array.Empty<string>();

    /// <summary>True when the levels were obeyed and the hand-back verified.</summary>
    [JsonIgnore]
    public bool IsControllable => OverallVerdict == "fan controllable";
}
