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
    private const int MaxConsecutiveExternalSteals = 5;
    private const long StealResetWindowMs = 15_000;
    private static readonly TimeSpan StartupGrace = TimeSpan.FromSeconds(30);

    private readonly FanServiceSession _session;
    private readonly TimeSpan _recoveryCooldown;
    private readonly DateTimeOffset _startedAt = DateTimeOffset.Now;
    private readonly ConcurrentDictionary<string, FanCurveDto> _curves =
        new(FanCurvePolicy.Defaults.ToDictionary(k => k.Key, v => FanCurvePolicy.Clone(v.Value)));
    private readonly object _desiredSync = new();
    private ControlMode _desiredMode = ControlMode.Bios;
    private string _desiredProfile = "balanced";
    private int _desiredManualLevel = FanLevels.High;
    private readonly Dictionary<string, FanCurveDto> _desiredCurves = new(StringComparer.Ordinal);
    private long _userIntentVersion;
    private int _recoveryInFlight;
    private long _lastRecoveryAttemptTick = long.MinValue / 2;
    private long _controlRestoredAtTick;
    private int _consecutiveStealRecoveries;
    private volatile bool _disposed;
    private TelemetrySnapshot? _latest;

    public ServiceFanBackend() : this(new FanServiceSession()) { }

    /// <summary>Test/DI seam: supply a session already pointed at a fixture pipe.</summary>
    public ServiceFanBackend(FanServiceSession session, TimeSpan? recoveryCooldown = null)
    {
        _session = session;
        _recoveryCooldown = recoveryCooldown ?? TimeSpan.FromSeconds(2);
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
    {
        long version;
        lock (_desiredSync)
        {
            version = ++_userIntentVersion;
            if (mode == ControlMode.Bios)
            {
                _desiredMode = ControlMode.Bios;
                _consecutiveStealRecoveries = 0;
            }
        }

        var error = Error(await _session.CommandAsync(new SetModeMessage(mode switch
        {
            ControlMode.Bios => FanMode.Bios,
            ControlMode.Manual => FanMode.Manual,
            _ => FanMode.Smart,
        }), cancellationToken).ConfigureAwait(false));

        if (error is null && mode != ControlMode.Bios)
        {
            lock (_desiredSync)
            {
                if (_userIntentVersion == version)
                {
                    _desiredMode = mode;
                    _consecutiveStealRecoveries = 0;
                    if (_latest is { } latest)
                    {
                        _desiredProfile = latest.ActiveProfileId;
                        if (mode == ControlMode.Manual && FanLevels.IsSupported(latest.FanLevel))
                        {
                            _desiredManualLevel = latest.FanLevel;
                        }
                    }
                }
            }
        }

        return error;
    }

    public async Task<string?> SetManualLevelAsync(int level, CancellationToken cancellationToken = default)
    {
        if (!FanLevels.IsSupported(level))
        {
            return "Supported manual levels are 0–7 and Disengaged (0x40).";
        }

        long version;
        lock (_desiredSync)
        {
            version = ++_userIntentVersion;
        }

        var error = Error(await _session.CommandAsync(new SetLevelMessage(level), cancellationToken).ConfigureAwait(false));
        if (error is null)
        {
            lock (_desiredSync)
            {
                if (_userIntentVersion == version)
                {
                    _desiredMode = ControlMode.Manual;
                    _desiredManualLevel = level;
                    _consecutiveStealRecoveries = 0;
                    if (_latest is { } latest)
                    {
                        _desiredProfile = latest.ActiveProfileId;
                    }
                }
            }
        }

        return error;
    }

    public async Task<string?> ActivateProfileAsync(string profileId, CancellationToken cancellationToken = default)
    {
        var error = Error(await _session.CommandAsync(new SetProfileMessage(profileId), cancellationToken).ConfigureAwait(false));
        if (error is null)
        {
            lock (_desiredSync)
            {
                _desiredProfile = profileId;
            }
        }

        return error;
    }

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
            lock (_desiredSync)
            {
                _desiredCurves[profileId] = FanCurvePolicy.Clone(dto);
            }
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

        MaybeScheduleRecovery(status);
    }

    private void MaybeScheduleRecovery(StatusMessage status)
    {
        if (_disposed)
        {
            return;
        }

        if (!string.Equals(status.Mode, "bios", StringComparison.OrdinalIgnoreCase))
        {
            if (string.Equals(status.FanController, "thinkfan", StringComparison.OrdinalIgnoreCase))
            {
                lock (_desiredSync)
                {
                    if (_consecutiveStealRecoveries > 0 &&
                        Environment.TickCount64 - _controlRestoredAtTick >= StealResetWindowMs)
                    {
                        _consecutiveStealRecoveries = 0;
                    }
                }
            }

            return;
        }

        ControlMode desiredMode;
        string desiredProfile;
        int desiredManualLevel;
        long intentVersion;
        int stealCount;
        Dictionary<string, FanCurveDto> desiredCurvesCopy;

        lock (_desiredSync)
        {
            desiredMode = _desiredMode;
            desiredProfile = _desiredProfile;
            desiredManualLevel = _desiredManualLevel;
            intentVersion = _userIntentVersion;
            stealCount = _consecutiveStealRecoveries;
            desiredCurvesCopy = _desiredCurves.ToDictionary(k => k.Key, v => FanCurvePolicy.Clone(v.Value), StringComparer.Ordinal);
        }

        if (desiredMode == ControlMode.Bios)
        {
            return;
        }

        if (status is not { TelemetryValid: true, WritesEnabled: true, CanTakeControl: true } ||
            !string.Equals(status.FanController, "bios", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var isFirmwareSteal = false;
        if (!string.IsNullOrWhiteSpace(status.Notice))
        {
            var notice = status.Notice;
            if (string.Equals(notice, "BIOS requested", StringComparison.OrdinalIgnoreCase) ||
                notice.Contains("Fan RPM remained too low", StringComparison.OrdinalIgnoreCase) ||
                notice.Contains("Another writer owns the fan", StringComparison.OrdinalIgnoreCase) ||
                notice.Contains("Conflicting fan tool", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (notice.Contains("EC temperature reached", StringComparison.OrdinalIgnoreCase))
            {
                if (status.HottestC is not { } hottest ||
                    hottest > FanSafety.ThresholdC - FanSafety.RecoveryHysteresisC)
                {
                    return;
                }
            }

            isFirmwareSteal = notice.Contains("changed the fan byte", StringComparison.OrdinalIgnoreCase);
            if (isFirmwareSteal && stealCount >= MaxConsecutiveExternalSteals)
            {
                return;
            }
        }

        if (Environment.TickCount64 - Volatile.Read(ref _lastRecoveryAttemptTick) < (long)_recoveryCooldown.TotalMilliseconds)
        {
            return;
        }

        if (Interlocked.CompareExchange(ref _recoveryInFlight, 1, 0) != 0)
        {
            return;
        }

        _ = Task.Run(() => RecoverModeAsync(
            status, desiredMode, desiredProfile, desiredManualLevel,
            desiredCurvesCopy, intentVersion, isFirmwareSteal));
    }

    private async Task RecoverModeAsync(
        StatusMessage status,
        ControlMode desiredMode,
        string desiredProfile,
        int desiredManualLevel,
        Dictionary<string, FanCurveDto> desiredCurvesCopy,
        long intentVersion,
        bool isFirmwareSteal)
    {
        try
        {
            Volatile.Write(ref _lastRecoveryAttemptTick, Environment.TickCount64);

            foreach (var (id, dto) in desiredCurvesCopy)
            {
                if (!IsCurrentIntent(intentVersion))
                {
                    return;
                }

                if (status.Curves is null ||
                    !status.Curves.TryGetValue(id, out var existing) ||
                    !CurvesEqual(existing, dto))
                {
                    if (await _session.CommandAsync(new SetCurveMessage(id, dto)).ConfigureAwait(false) is not null)
                    {
                        return;
                    }
                }
            }

            if (!IsCurrentIntent(intentVersion))
            {
                return;
            }

            if (!string.Equals(status.Profile, desiredProfile, StringComparison.OrdinalIgnoreCase))
            {
                if (await _session.CommandAsync(new SetProfileMessage(desiredProfile)).ConfigureAwait(false) is not null)
                {
                    return;
                }
            }

            if (!IsCurrentIntent(intentVersion))
            {
                return;
            }

            IpcMessage modeCommand = desiredMode == ControlMode.Manual
                ? new SetLevelMessage(desiredManualLevel)
                : new SetModeMessage(FanMode.Smart);

            if (await _session.CommandAsync(modeCommand).ConfigureAwait(false) is null)
            {
                lock (_desiredSync)
                {
                    if (_userIntentVersion == intentVersion)
                    {
                        if (isFirmwareSteal)
                        {
                            _consecutiveStealRecoveries++;
                        }

                        _controlRestoredAtTick = Environment.TickCount64;
                    }
                }
            }
        }
        catch
        {
            // Best-effort; next status tick retries after cooldown.
        }
        finally
        {
            Interlocked.Exchange(ref _recoveryInFlight, 0);
        }
    }

    private bool IsCurrentIntent(long version)
    {
        if (_disposed)
        {
            return false;
        }

        lock (_desiredSync)
        {
            return _userIntentVersion == version && _desiredMode != ControlMode.Bios;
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
        _disposed = true;
        await Task.CompletedTask;
        _session.Dispose();
    }
}
