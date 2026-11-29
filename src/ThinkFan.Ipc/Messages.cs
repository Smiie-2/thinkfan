using System.Text.Json.Serialization;

namespace ThinkFan.Ipc;

/// <summary>Base type for one line in the ThinkFan service/UI protocol.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(HelloMessage), "hello")]
[JsonDerivedType(typeof(StatusMessage), "status")]
[JsonDerivedType(typeof(SetModeMessage), "setMode")]
[JsonDerivedType(typeof(SetLevelMessage), "setLevel")]
[JsonDerivedType(typeof(SetProfileMessage), "setProfile")]
[JsonDerivedType(typeof(HeartbeatMessage), "heartbeat")]
[JsonDerivedType(typeof(AckMessage), "ack")]
[JsonDerivedType(typeof(ErrorMessage), "error")]
public abstract record IpcMessage;

public sealed record HelloMessage(string Client, int ProtocolVersion = 1) : IpcMessage;
public sealed record StatusMessage(string Mode, int FanLevel, int Rpm, IReadOnlyList<double> Temps, string FanController,
    string Profile = "balanced", bool TelemetryValid = false, bool CanTakeControl = false, bool WritesEnabled = false,
    string? Notice = null, int? CpuC = null, int? HottestC = null) : IpcMessage;
public enum FanMode { Bios, Smart, Manual }
public sealed record SetModeMessage(FanMode Mode) : IpcMessage;
public sealed record SetLevelMessage(int Level) : IpcMessage;
public sealed record SetProfileMessage(string Profile) : IpcMessage;
public sealed record HeartbeatMessage(long Timestamp) : IpcMessage;
public sealed record AckMessage(string? RequestId = null) : IpcMessage;
public sealed record ErrorMessage(string Code, string Message, string? RequestId = null) : IpcMessage;
