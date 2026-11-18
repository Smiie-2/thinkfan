using ThinkFan.App.Models;

namespace ThinkFan.App.Backends;

/// <summary>
/// The single seam between the UI and whatever actually owns the fan.
/// <para>
/// Phase 2 ships <see cref="SimulatedFanBackend"/>. Phase 3+ replaces it with an IPC client to
/// ThinkFan.Service (JSON lines over a named pipe), which in turn wraps ThinkFan.Core. The UI
/// never references the EC, PawnIO, or any driver — it only sees this interface.
/// </para>
/// </summary>
public interface IFanBackend : IAsyncDisposable
{
    /// <summary>Human-readable backend name shown in Settings (e.g. "Simulator", "ThinkFan Service").</summary>
    string DisplayName { get; }

    /// <summary>True when this backend touches real hardware. Always false for the simulator.</summary>
    bool IsSimulated { get; }

    /// <summary>Start streaming telemetry. Safe to call once.</summary>
    Task StartAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Fires roughly once per second with the current sensor/fan state.
    /// Raised on a background thread — marshal to the UI dispatcher before touching controls.
    /// </summary>
    event EventHandler<TelemetrySnapshot>? TelemetryUpdated;

    /// <summary>The most recent snapshot, or null before the first poll.</summary>
    TelemetrySnapshot? Latest { get; }

    /// <summary>Select BIOS / Smart / Manual.</summary>
    Task SetModeAsync(ControlMode mode, CancellationToken cancellationToken = default);

    /// <summary>Fix the fan at a level 0-7 (implies <see cref="ControlMode.Manual"/>).</summary>
    Task SetManualLevelAsync(int level, CancellationToken cancellationToken = default);

    /// <summary>Activate a profile by id; applies its curve and preferred mode.</summary>
    Task ActivateProfileAsync(string profileId, CancellationToken cancellationToken = default);

    /// <summary>Push edited curve points for a profile into the engine.</summary>
    Task UpdateCurveAsync(string profileId, IReadOnlyList<CurvePoint> points, CancellationToken cancellationToken = default);

    /// <summary>List the profiles the backend knows about.</summary>
    Task<IReadOnlyList<FanProfile>> GetProfilesAsync(CancellationToken cancellationToken = default);

    /// <summary>Create a copy of a profile. Returns the new profile.</summary>
    Task<FanProfile> DuplicateProfileAsync(string profileId, string newName, CancellationToken cancellationToken = default);

    /// <summary>Arm/disarm the failsafe (max fan at <see cref="FanSafety.ThresholdC"/>).</summary>
    Task SetFailsafeArmedAsync(bool armed, CancellationToken cancellationToken = default);
}
