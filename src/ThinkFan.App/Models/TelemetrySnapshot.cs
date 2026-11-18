namespace ThinkFan.App.Models;

/// <summary>
/// One telemetry frame from the backend. Immutable so it can be handed to the UI thread freely.
/// </summary>
public sealed record TelemetrySnapshot(
    DateTimeOffset Timestamp,
    double CpuTempC,
    double MainboardTempC,
    double SsdTempC,
    int FanRpm,
    int FanLevel,
    ControlMode Mode,
    ControlOwner Owner,
    string ActiveProfileName,
    bool FailsafeArmed,
    double FailsafeThresholdC)
{
    public bool FailsafeTriggered => Owner == ControlOwner.Failsafe;

    public string OwnerDisplay => Owner switch
    {
        ControlOwner.Bios => "BIOS in control",
        ControlOwner.ThinkFan => "ThinkFan in control",
        _ => "Failsafe",
    };
}
