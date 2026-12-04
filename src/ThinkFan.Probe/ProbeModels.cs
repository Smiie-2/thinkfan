namespace ThinkFan.Probe;

public sealed record DiagnosticReport(
    int SchemaVersion,
    string ToolVersion,
    DateTimeOffset GeneratedUtc,
    string Mode,
    MachineMetadata Machine,
    EnvironmentSnapshot Environment,
    IReadOnlyList<TransportProbeResult> TransportProbes,
    EcProbeReport? Probe,
    WriteVerificationReport? WriteVerification,
    IReadOnlyList<string> Notes);

public sealed record MachineMetadata(
    string? Manufacturer,
    string? SystemFamily,
    string? Model,
    string? ModelPrefix,
    string? SystemSkuNumber,
    string? BaseBoardProduct,
    string? BiosVersion,
    string? BiosReleaseDate,
    int? EcMajorVersion,
    int? EcMinorVersion,
    string? CpuName,
    string OsVersion,
    string OsArchitecture,
    bool IsElevated,
    string PawnIoServiceState,
    string? PawnIoLibVersion,
    IReadOnlyList<string> Errors);

public sealed record ThermalServiceStatus(string Name, string State, string? StartMode);

public sealed record EnvironmentSnapshot(
    IReadOnlyList<string> CompetingFanTools,
    IReadOnlyList<ThermalServiceStatus> ThermalServices,
    IReadOnlyList<string> Errors);

public sealed record TransportProbeResult(
    string LayoutName,
    string ModuleName,
    bool ModuleFound,
    bool? ModuleSha256Matched,
    bool Succeeded,
    string? InitialFanControlHex,
    string? Error);

public sealed record SensorSummary(
    string RegisterHex,
    string Name,
    int ValidSamples,
    int AbsentSamples,
    int? MinCelsius,
    int? MaxCelsius,
    int DistinctValueCount);

public sealed record TimingSummary(
    double MinMs,
    double MedianMs,
    double MaxMs,
    int ErrorCount);

public sealed record ControlSummary(
    IReadOnlyList<string> ObservedControlsHex,
    bool AlwaysBiosAuto,
    IReadOnlyList<string> ObservedFanSelectHex,
    int? RpmMin,
    int? RpmMax,
    int ImplausibleRpmCount);

public sealed record WriteStepResult(
    string TargetLabel,
    byte TargetControlByte,
    string? ReadBackHex,
    int? MinRpm,
    int? MaxRpm,
    int? FinalRpm,
    int? MaxTempC,
    bool ExternalOverwriteDetected,
    bool AbortedForSafety,
    string? Error);

public sealed record DualFanCheckResult(
    string? InitialFanSelectHex,
    int? Fan1Rpm,
    int? Fan2Rpm,
    string? Fan2ControlHex,
    bool DualFanLikely,
    string? Error);

public sealed record WriteVerificationReport(
    DateTimeOffset StartedUtc,
    DateTimeOffset FinishedUtc,
    string? AbortedReason,
    int? BaselineRpm,
    string? BaselineControlHex,
    IReadOnlyList<WriteStepResult> Steps,
    DualFanCheckResult? DualFanCheck,
    bool BiosHandbackVerified,
    bool RpmResponded,
    IReadOnlyList<string> Errors);
