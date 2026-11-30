using System.Text.Json.Serialization;

namespace ThinkFan.Ipc;

/// <summary>Base type for one line in the ThinkFan service/UI protocol.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(HelloMessage), "hello")]
[JsonDerivedType(typeof(StatusMessage), "status")]
[JsonDerivedType(typeof(SetModeMessage), "setMode")]
[JsonDerivedType(typeof(SetLevelMessage), "setLevel")]
[JsonDerivedType(typeof(SetProfileMessage), "setProfile")]
[JsonDerivedType(typeof(SetThresholdMessage), "setThreshold")]
[JsonDerivedType(typeof(SetCurveMessage), "setCurve")]
[JsonDerivedType(typeof(HeartbeatMessage), "heartbeat")]
[JsonDerivedType(typeof(AckMessage), "ack")]
[JsonDerivedType(typeof(ErrorMessage), "error")]
public abstract record IpcMessage;

public sealed record HelloMessage(string Client, int ProtocolVersion = 1) : IpcMessage;

/// <param name="Thresholds">
/// Effective per-profile boost threshold in °C, keyed by built-in profile id. This is the only
/// user-editable curve parameter: the service still writes only levels 2 and 5.
/// </param>
/// <param name="ThresholdC">Boost threshold of the currently selected profile, °C.</param>
public sealed record StatusMessage(string Mode, int FanLevel, int Rpm, IReadOnlyList<double> Temps, string FanController,
    string Profile = "balanced", bool TelemetryValid = false, bool CanTakeControl = false, bool WritesEnabled = false,
    string? Notice = null, int? CpuC = null, int? HottestC = null,
    IReadOnlyDictionary<string, int>? Thresholds = null, int? ThresholdC = null,
    IReadOnlyDictionary<string, FanCurveDto>? Curves = null, FanCurveDto? ActiveCurve = null) : IpcMessage;
public enum FanMode { Bios, Smart, Manual }
public sealed record SetModeMessage(FanMode Mode) : IpcMessage;
public sealed record SetLevelMessage(int Level) : IpcMessage;
public sealed record SetProfileMessage(string Profile) : IpcMessage;

/// <summary>Change the boost threshold of a built-in Smart profile. Validated against <see cref="BoostThresholdPolicy"/>.</summary>
public sealed record SetThresholdMessage(string Profile, int ThresholdC) : IpcMessage;

/// <summary>Update the multi-point % fan curve and hysteresis for a built-in Smart profile.</summary>
public sealed record SetCurveMessage(string Profile, FanCurveDto Curve) : IpcMessage;

public sealed record HeartbeatMessage(long Timestamp) : IpcMessage;
public sealed record AckMessage(string? RequestId = null) : IpcMessage;
public sealed record ErrorMessage(string Code, string Message, string? RequestId = null) : IpcMessage;
