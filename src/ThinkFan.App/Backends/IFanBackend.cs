using ThinkFan.App.Models;

namespace ThinkFan.App.Backends;

/// <summary>
/// The single seam between the UI and whatever owns the fan. The shipping app has exactly one
/// implementation, <see cref="ServiceFanBackend"/>, which speaks the local named-pipe protocol to
/// ThinkFan.Service. No simulator ships in Release and there is no silent fallback: when the
/// service is missing the UI shows a disconnected state instead of inventing telemetry.
/// </summary>
public interface IFanBackend : IAsyncDisposable
{
    /// <summary>Human-readable backend name shown in Settings (e.g. "ThinkFan Service").</summary>
    string DisplayName { get; }

    /// <summary>True once a status frame has been received from the service.</summary>
    bool IsConnected { get; }

    /// <summary>Explains why the link is down (or the last service error), when there is one.</summary>
    string? ConnectionError { get; }

    /// <summary>Start the background connect/heartbeat/poll loop. Safe to call once.</summary>
    Task StartAsync(CancellationToken cancellationToken = default);

    /// <summary>Fires about once per second with the current service state, on a background thread.</summary>
    event EventHandler<TelemetrySnapshot>? TelemetryUpdated;

    /// <summary>Fires when the link state or last error changes.</summary>
    event EventHandler? ConnectionChanged;

    /// <summary>Fires when any profile curve or threshold changes (on connect, reconnect, or save).</summary>
    event EventHandler? ThresholdsChanged;

    /// <summary>The most recent snapshot, or null before the first poll.</summary>
    TelemetrySnapshot? Latest { get; }

    /// <summary>Select BIOS / Smart / Manual. Returns the service's error message, or null on success.</summary>
    Task<string?> SetModeAsync(ControlMode mode, CancellationToken cancellationToken = default);

    /// <summary>Fix the fan at level 0–7 or Disengaged (0x40) (implies <see cref="ControlMode.Manual"/>).</summary>
    Task<string?> SetManualLevelAsync(int level, CancellationToken cancellationToken = default);

    /// <summary>Activate a built-in profile by id; the service follows its curve in Smart mode.</summary>
    Task<string?> ActivateProfileAsync(string profileId, CancellationToken cancellationToken = default);

    /// <summary>Save a built-in profile's multi-point % curve and hysteresis through validated IPC.</summary>
    Task<string?> SetCurveAsync(string profileId, IReadOnlyList<CurvePoint> points, int hysteresisC,
        CancellationToken cancellationToken = default);

    /// <summary>List the profiles the service knows about, with their effective curves.</summary>
    Task<IReadOnlyList<FanProfile>> GetProfilesAsync(CancellationToken cancellationToken = default);
}
