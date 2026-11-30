using System.Collections.Concurrent;
using ThinkFan.App.Models;
using ThinkFan.Ipc;

namespace ThinkFan.App.Backends;

/// <summary>
/// The shipping backend: a thin adapter over <see cref="FanServiceSession"/>, which owns the pipe
/// to ThinkFan.Service. Every reading and every write goes through the service; this class never
/// touches hardware, invents telemetry or falls back to a simulator.
/// </summary>
public sealed class ServiceFanBackend : IFanBackend
{
    private static readonly TimeSpan StartupGrace = TimeSpan.FromSeconds(30);

    private readonly FanServiceSession _session;
    private readonly DateTimeOffset _startedAt = DateTimeOffset.Now;
    private readonly ConcurrentDictionary<string, int> _thresholds = new(BoostThresholdPolicy.Defaults);
    private TelemetrySnapshot? _latest;

    public ServiceFanBackend() : this(new FanServiceSession()) { }

    /// <summary>Test/DI seam: supply a session already pointed at a fixture pipe.</summary>
    public ServiceFanBackend(FanServiceSession session)
    {
        _session = session;
        _session.StatusReceived += (_, status) => OnStatus(status);
        _session.StateChanged += (_, _) => ConnectionChanged?.Invoke(this, EventArgs.Empty);
    }

    public string DisplayName => "ThinkFan Service";

    public bool IsConnected => _session.LastStatus?.TelemetryValid == true;

    public string? ConnectionError
    {
        get
        {
            var status = _session.LastStatus;
            if (status?.TelemetryValid == true)
            {
                return status.Notice;
            }

            if (_session.State == ServiceConnectionState.Connecting)
            {
                return "Connecting to the ThinkFan service…";
            }

            if (_session.LastError is { } error)
            {
                return error;
            }

            return DateTimeOffset.Now - _startedAt < StartupGrace
                ? "Waiting for the ThinkFan service. Start it in an elevated PowerShell with Start-Service ThinkFan."
                : "The ThinkFan service is not reachable. Check that ThinkFan is installed and running (see Event Viewer → Application).";
        }
    }

    public TelemetrySnapshot? Latest => _latest;

    public event EventHandler<TelemetrySnapshot>? TelemetryUpdated;

    public event EventHandler? ConnectionChanged;

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        _session.Start();
        return Task.CompletedTask;
    }

    public async Task<string?> SetModeAsync(ControlMode mode, CancellationToken cancellationToken = default)
        => Error(await _session.CommandAsync(new SetModeMessage(mode switch
        {
            ControlMode.Bios => FanMode.Bios,
            ControlMode.Manual => FanMode.Manual,
            _ => FanMode.Smart,
        }), cancellationToken).ConfigureAwait(false));

    public async Task<string?> SetManualLevelAsync(int level, CancellationToken cancellationToken = default)
    {
        if (level is not (FanLevels.Low or FanLevels.High))
        {
            return $"This build only supports manual levels {FanLevels.Low} and {FanLevels.High}.";
        }

        return Error(await _session.CommandAsync(new SetLevelMessage(level), cancellationToken).ConfigureAwait(false));
    }

    public async Task<string?> ActivateProfileAsync(string profileId, CancellationToken cancellationToken = default)
        => Error(await _session.CommandAsync(new SetProfileMessage(profileId), cancellationToken).ConfigureAwait(false));

    public async Task<string?> SetThresholdAsync(string profileId, int thresholdC, CancellationToken cancellationToken = default)
    {
        if (!_thresholds.TryGetValue(profileId, out var current))
        {
            return "Only Silent, Balanced and Performance can be edited.";
        }

        if (thresholdC is < FanProfile.MinThresholdC or > FanProfile.MaxThresholdC)
        {
            return $"Boost threshold must be {FanProfile.MinThresholdC}–{FanProfile.MaxThresholdC} °C.";
        }

        if (thresholdC == current)
        {
            return null;
        }

        var error = Error(await _session.CommandAsync(new SetThresholdMessage(profileId, thresholdC), cancellationToken)
            .ConfigureAwait(false));
        if (error is null)
        {
            _thresholds[profileId] = thresholdC;
        }

        return error;
    }

    public Task<IReadOnlyList<FanProfile>> GetProfilesAsync(CancellationToken cancellationToken = default)
    {
        var list = FanProfile.CreateDefaults()
            .Select(p => p.WithThreshold(_thresholds.TryGetValue(p.Id, out var t) ? t : p.ThresholdC))
            .ToList();
        return Task.FromResult<IReadOnlyList<FanProfile>>(list);
    }

    private void OnStatus(StatusMessage status)
    {
        // Keep the cached thresholds authoritative for the editor even while disconnected.
        if (status.Thresholds is { Count: >= 0 } thresholds)
        {
            foreach (var (id, value) in thresholds)
            {
                _thresholds[id] = value;
            }
        }

        var snapshot = Map(status);
        _latest = snapshot;
        TelemetryUpdated?.Invoke(this, snapshot);
    }

    private TelemetrySnapshot Map(StatusMessage s)
    {
        var mode = s.Mode switch
        {
            "smart" => ControlMode.Smart,
            "manual" => ControlMode.Manual,
            _ => ControlMode.Bios,
        };

        var owner = s.FanController switch
        {
            "bios" => ControlOwner.Bios,
            "thinkfan" => ControlOwner.ThinkFan,
            "unconfirmed" or "external" => ControlOwner.Unknown,
            _ => s.Mode == "bios" ? ControlOwner.Bios : ControlOwner.Unknown,
        };

        // A service-reported notice with firmware back in charge is a safety stop, not a user BIOS choice.
        if (owner == ControlOwner.Bios && s.Mode != "bios" && !string.IsNullOrEmpty(s.Notice))
        {
            owner = ControlOwner.Failsafe;
        }

        var profileName = s.Profile switch
        {
            "silent" => "Silent",
            "performance" => "Performance",
            _ => "Balanced",
        };

        return new TelemetrySnapshot(
            DateTimeOffset.Now,
            s.CpuC,
            s.HottestC,
            Math.Max(0, s.Rpm),
            s.FanLevel is 2 or 5 ? s.FanLevel : 0,
            mode,
            owner,
            profileName,
            s.ThresholdC ?? (_thresholds.TryGetValue(s.Profile, out var t) ? t : null),
            s.TelemetryValid,
            s.WritesEnabled,
            s.Notice);
    }

    private static string? Error(ErrorMessage? error) => error is null ? null : $"{error.Message}";

    public async ValueTask DisposeAsync()
    {
        await Task.CompletedTask;
        _session.Dispose();
    }
}
