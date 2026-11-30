namespace ThinkFan.App.Models;

/// <summary>
/// One telemetry frame from the ThinkFan service. Immutable so it can be handed to the UI thread.
/// Only fields the service actually reports are present: CPU sensor (EC 0x78), the hottest valid
/// EC sensor, fan RPM and level, ownership, mode and the active profile's boost threshold.
/// </summary>
public sealed record TelemetrySnapshot(
    DateTimeOffset Timestamp,
    int? CpuTempC,
    int? HottestC,
    int FanRpm,
    int FanLevel,
    ControlMode Mode,
    ControlOwner Owner,
    string ActiveProfileId,
    string ActiveProfileName,
    int? BoostThresholdC,
    bool TelemetryValid,
    bool WritesEnabled,
    string? Notice)
{
    public static TelemetrySnapshot Offline(DateTimeOffset when, string notice) =>
        new(when, null, null, 0, 0, ControlMode.Bios, ControlOwner.Unknown, "balanced", "—", null, false, false, notice);

    public double CpuTempDisplayC => CpuTempC ?? 0;

    public string OwnerDisplay => Owner switch
    {
        ControlOwner.Bios => "Firmware in control",
        ControlOwner.ThinkFan => "ThinkFan in control",
        ControlOwner.Failsafe => "Safety stop",
        ControlOwner.External => "External / unconfirmed",
        _ => "No telemetry",
    };
}
