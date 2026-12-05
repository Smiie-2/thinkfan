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
    private readonly ConcurrentDictionary<string, FanCurveDto> _curves =
        new(FanCurvePolicy.Defaults.ToDictionary(k => k.Key, v => FanCurvePolicy.Clone(v.Value)));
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

    private bool IsLinkUp => _session.State is ServiceConnectionState.Connected or ServiceConnectionState.Faulted;

    public bool IsConnected => IsLinkUp && _session.LastStatus?.TelemetryValid == true;

    public string? ConnectionError
    {
        get
        {
            var status = _session.LastStatus;
            if (IsLinkUp && status?.TelemetryValid == true)
            {
                return IsRealNotice(status.Notice) ? status.Notice : null;
            }

            if (IsLinkUp && status is { TelemetryValid: false })
            {
                return IsRealNotice(status.Notice)
                    ? status.Notice
                    : "Waiting for valid thermal telemetry from the ThinkFan service…";
            }

            if (_session.LastError is { } error)
            {
                return error;
            }

            if (_session.State == ServiceConnectionState.Connecting &&
                DateTimeOffset.Now - _startedAt < TimeSpan.FromSeconds(2.5))
            {
                return "Connecting to the ThinkFan service…";
            }

            return DateTimeOffset.Now - _startedAt < StartupGrace
                ? OperatingSystem.IsLinux()
                    ? "Waiting for the ThinkFan service. Start it with: sudo systemctl start thinkfan"
                    : "Waiting for the ThinkFan service. Start it in an elevated PowerShell with Start-Service ThinkFan."
                : OperatingSystem.IsLinux()
                    ? "The ThinkFan service is not reachable. Check that thinkfan.service is installed and running (journalctl -u thinkfan)."
                    : "The ThinkFan service is not reachable. Check that ThinkFan is installed and running (see Event Viewer → Application).";
        }
    }

    public TelemetrySnapshot? Latest => _latest;

    public event EventHandler<TelemetrySnapshot>? TelemetryUpdated;

    public event EventHandler? ConnectionChanged;

    public event EventHandler? ThresholdsChanged;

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
        if (!FanLevels.IsSupported(level))
        {
            return "Supported manual levels are 0–7 and Disengaged (0x40).";
        }

        return Error(await _session.CommandAsync(new SetLevelMessage(level), cancellationToken).ConfigureAwait(false));
    }

    public async Task<string?> ActivateProfileAsync(string profileId, CancellationToken cancellationToken = default)
        => Error(await _session.CommandAsync(new SetProfileMessage(profileId), cancellationToken).ConfigureAwait(false));

    public async Task<string?> SetCurveAsync(string profileId, IReadOnlyList<CurvePoint> points, int hysteresisC,
        CancellationToken cancellationToken = default)
    {
        if (!_curves.ContainsKey(profileId))
        {
            return "Only Silent, Balanced and Performance can be edited.";
        }

        var dto = new FanCurveDto(points.Select(p => p.ToDto()).ToArray(), hysteresisC);
        if (!FanCurvePolicy.Validate(profileId, dto, out var validationError))
        {
            return validationError;
        }

        var error = Error(await _session.CommandAsync(new SetCurveMessage(profileId, dto), cancellationToken)
            .ConfigureAwait(false));
        if (error is null)
        {
            _curves[profileId] = FanCurvePolicy.Clone(dto);
            ThresholdsChanged?.Invoke(this, EventArgs.Empty);
        }

        return error;
    }

    public Task<IReadOnlyList<FanProfile>> GetProfilesAsync(CancellationToken cancellationToken = default)
    {
        var list = FanProfile.CreateDefaults()
            .Select(p => _curves.TryGetValue(p.Id, out var dto) ? p.WithCurve(dto) : p)
            .ToList();
        return Task.FromResult<IReadOnlyList<FanProfile>>(list);
    }

    private void OnStatus(StatusMessage status)
    {
        var curvesChanged = false;
        if (status.Curves is { Count: > 0 } curves)
        {
            foreach (var (id, dto) in curves)
            {
                if (!_curves.TryGetValue(id, out var existing) || !CurvesEqual(existing, dto))
                {
                    _curves[id] = FanCurvePolicy.Clone(dto);
                    curvesChanged = true;
                }
            }
        }

        var snapshot = Map(status);
        _latest = snapshot;
        TelemetryUpdated?.Invoke(this, snapshot);
        if (curvesChanged)
        {
            ThresholdsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private static bool CurvesEqual(FanCurveDto a, FanCurveDto b)
    {
        if (a.HysteresisC != b.HysteresisC || a.Points.Count != b.Points.Count)
        {
            return false;
        }

        for (var i = 0; i < a.Points.Count; i++)
        {
            if (Math.Abs(a.Points[i].TempC - b.Points[i].TempC) > 0.05 ||
                Math.Abs(a.Points[i].Percent - b.Points[i].Percent) > 0.05)
            {
                return false;
            }
        }

        return true;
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
            "unconfirmed" or "external" => s.TelemetryValid ? ControlOwner.External : ControlOwner.Unknown,
            _ => s.Mode == "bios" && s.TelemetryValid ? ControlOwner.Bios : ControlOwner.Unknown,
        };

        // A service-reported fault/safety notice with firmware back in charge is a safety stop, not a user BIOS choice.
        if (owner == ControlOwner.Bios && IsRealNotice(s.Notice))
        {
            owner = ControlOwner.Failsafe;
        }

        var profileName = s.Profile switch
        {
            "silent" => "Silent",
            "performance" => "Performance",
            _ => "Balanced",
        };

        var activeThreshold = _curves.TryGetValue(s.Profile, out var curve)
            ? curve.Points.FirstOrDefault(p => FanCurvePolicy.PercentToEcLevel(p.Percent) >= 5) is { } pt
                ? (int)Math.Round(pt.TempC)
                : s.ThresholdC
            : s.ThresholdC;

        return new TelemetrySnapshot(
            DateTimeOffset.Now,
            s.CpuC,
            s.HottestC,
            Math.Max(0, s.Rpm),
            FanLevels.IsSupported(s.FanLevel) ? s.FanLevel : 0,
            mode,
            owner,
            s.Profile,
            profileName,
            activeThreshold,
            s.TelemetryValid,
            s.WritesEnabled,
            IsRealNotice(s.Notice) ? s.Notice : null);
    }

    private static bool IsRealNotice(string? notice) =>
        !string.IsNullOrWhiteSpace(notice) &&
        !string.Equals(notice, "BIOS requested", StringComparison.OrdinalIgnoreCase);

    private static string? Error(ErrorMessage? error) => error is null ? null : $"{error.Message}";

    public async ValueTask DisposeAsync()
    {
        await Task.CompletedTask;
        _session.Dispose();
    }
}
