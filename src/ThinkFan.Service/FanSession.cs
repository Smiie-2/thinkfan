using ThinkFan.Core.Ec;
using ThinkFan.Core.Hardware;
using ThinkFan.Core.Profiles;
using ThinkFan.Ipc;
using FanMode = ThinkFan.Ipc.FanMode;

namespace ThinkFan.Service;

/// <summary>Release policy for one fan. All calls run on the same serialized worker, including cleanup.</summary>
public sealed class FanSession(IFanHardware fan, ServiceOptions options, Func<string?> detectConflict,
    Action<string>? report = null, Func<TimeSpan>? clock = null)
{
    public const int CriticalC = 105;
    private static readonly TimeSpan MaxSampleAge = TimeSpan.FromSeconds(2);
    private FanMode _mode = FanMode.Bios;
    private string _profile = "balanced";
    private int _manualLevel = 5;
    private bool _connected, _hello;
    private TimeSpan? _heartbeat;
    private TimeSpan _sampledAt;
    private EcSnapshot? _sample;
    private int? _control, _asserted, _attempted;
    private int _restoreAttempts;
    private int _consecutiveReadFailures;
    private string? _fault, _blocking;
    private TimeSpan? _rpmLowSince;
    private readonly Dictionary<string, int> _thresholds = new(BoostThresholdPolicy.Defaults);
    private readonly Dictionary<string, FanCurveDto> _curves =
        FanCurvePolicy.Defaults.ToDictionary(k => k.Key, v => FanCurvePolicy.Clone(v.Value));
    private TimeSpan Now => clock?.Invoke() ?? TimeSpan.FromMilliseconds(Environment.TickCount64);
    private bool Pending => _asserted.HasValue || _attempted.HasValue;
    private bool HasLease => _connected && _heartbeat is { } last && Now - last < options.HeartbeatTimeout;
    private bool Valid => _sample is not null && Now - _sampledAt < MaxSampleAge;

    public void Connect()
    {
        _connected = true;
        _hello = false;
        _heartbeat = null;
        _consecutiveReadFailures = 0;
        _profile = "balanced";
        _manualLevel = 5;
    }

    public IpcMessage Handle(IpcMessage message)
    {
        CheckExpiry();
        if (message is HelloMessage hello)
        {
            if (hello.ProtocolVersion != 1) return new ErrorMessage("protocol", "Unsupported protocol version.");
            _hello = true;
            return Status();
        }
        if (!_hello) return new ErrorMessage("protocol", "Send Hello first.");
        if (message is HeartbeatMessage)
        {
            _heartbeat = Now;
            return new AckMessage();
        }
        if (!options.EnableWrites) return new ErrorMessage("writes-disabled", "Service is read-only.");
        if (message is SetModeMessage { Mode: FanMode.Bios })
        {
            Release("BIOS requested", attempt: true);
            if (!Pending) RefreshAndControl();
            return _control == 0x80 && !Pending ? new AckMessage() : Blocked();
        }
        if (!HasLease) return new ErrorMessage("heartbeat", "An active heartbeat is required for control.");
        if (_mode == FanMode.Bios && Pending) return Blocked();

        var previousProfile = _profile;
        switch (message)
        {
            case SetProfileMessage request when ProfileLibrary.FindBuiltIn(request.Profile) is { } profile:
                _profile = profile.Id;
                if (_mode != FanMode.Smart) return new AckMessage();
                break;
            case SetProfileMessage:
                return new ErrorMessage("unknown-profile", "Use Silent, Balanced, or Performance.");
            case SetLevelMessage { Level: var lvl } when FanCurvePolicy.IsSupportedManualLevel(lvl):
                _mode = FanMode.Manual; _manualLevel = lvl; break;
            case SetLevelMessage:
                return new ErrorMessage("invalid-level", "Supported manual levels are 0–7 and 64 (disengaged).");
            case SetCurveMessage request when FanCurvePolicy.Validate(request.Profile, request.Curve, out var curveError):
                _curves[request.Profile] = FanCurvePolicy.Clone(request.Curve);
                if (request.Curve.Points.FirstOrDefault(p => FanCurvePolicy.PercentToEcLevel(p.Percent) >= 5) is { } boostPt)
                {
                    _thresholds[request.Profile] = Math.Clamp((int)Math.Round(boostPt.TempC),
                        BoostThresholdPolicy.MinC, BoostThresholdPolicy.MaxC);
                }
                if (_mode != FanMode.Smart || request.Profile != _profile) return new AckMessage();
                break;
            case SetCurveMessage request:
                FanCurvePolicy.Validate(request.Profile, request.Curve, out var err);
                return new ErrorMessage("invalid-curve", err ?? "Invalid fan curve.");
            case SetThresholdMessage request when BoostThresholdPolicy.IsValid(request.Profile, request.ThresholdC):
                _thresholds[request.Profile] = request.ThresholdC;
                _curves[request.Profile] = new FanCurveDto(
                    [new(30, 25), new(request.ThresholdC, 63)],
                    BoostThresholdPolicy.HysteresisC);
                if (_mode != FanMode.Smart || request.Profile != _profile) return new AckMessage();
                break;
            case SetThresholdMessage:
                return new ErrorMessage("invalid-threshold",
                    $"Boost threshold must be {BoostThresholdPolicy.MinC}–{BoostThresholdPolicy.MaxC} °C for Silent, Balanced, or Performance.");
            case SetModeMessage { Mode: FanMode.Smart or FanMode.Manual } request:
                _mode = request.Mode; break;
            default:
                return new ErrorMessage("unsupported-message", "Unsupported request.");
        }

        _fault = null;
        if (!RefreshAndControl())
        {
            _profile = previousProfile;
            return Blocked();
        }
        return new AckMessage();
    }

    public StatusMessage Status()
    {
        var sample = Valid ? _sample : null;
        var owner = _control switch
        {
            0x80 when !Pending => "bios",
            _ when _mode != FanMode.Bios && _control == _asserted && _asserted.HasValue => "thinkfan",
            _ when Pending => "unconfirmed",
            null => "unknown",
            _ => "external",
        };
        var activeCurve = _curves.GetValueOrDefault(_profile, FanCurvePolicy.Defaults[_profile]);
        var curvesCopy = _curves.ToDictionary(k => k.Key, v => FanCurvePolicy.Clone(v.Value));
        return new(_mode.ToString().ToLowerInvariant(), _control ?? -1, sample?.FanRpm ?? -1,
            sample?.Temperatures.Where(t => t.IsValid).Select(t => (double)t.Celsius!.Value).ToArray() ?? [], owner,
            _profile, sample is not null, options.EnableWrites && _blocking is null && sample is not null &&
                (owner == "bios" || owner == "thinkfan") && sample.MaxTemperature < CriticalC,
            options.EnableWrites, _blocking ?? _fault, sample?.CpuTemperature, sample?.MaxTemperature,
            new Dictionary<string, int>(_thresholds), _thresholds.GetValueOrDefault(_profile, BoostThresholdPolicy.Defaults[_profile]),
            curvesCopy, FanCurvePolicy.Clone(activeCurve));
    }

    public void Maintain()
    {
        CheckExpiry();
        RefreshAndControl(allowTransientReadRetry: true);
    }

    public void Disconnect()
    {
        _connected = false;
        _heartbeat = null;
        Release("Client disconnected", attempt: true, quietIfIdle: true);
    }

    public void Shutdown() => Release("Service stopping", attempt: true, quietIfIdle: true);

    private bool RefreshAndControl(bool allowTransientReadRetry = false)
    {
        try
        {
            // Read live sensors, confirm ownership, apply at most one normal write, and verify it
            // under the same cooperative lock. No await or IPC I/O while the lock is held.
            var conflict = options.EnableWrites ? Conflict() : null;
            var sampleStarted = Now;
            var apply = WithEc(() =>
            {
                var snapshot = fan.ReadSnapshot();
                _control = snapshot.Control.Value;
                if (snapshot.CpuTemperature is not (>= 10 and <= 110) || snapshot.MaxTemperature is > 110 ||
                    snapshot.FanRpm < 0 || Now - sampleStarted >= MaxSampleAge)
                    throw new InvalidDataException("Thermal/RPM sample is invalid or too old.");
                _consecutiveReadFailures = 0;
                _sample = snapshot;
                _sampledAt = sampleStarted;
                _blocking = conflict ?? (_control == 0x80 || _control == _asserted ? null :
                    "EC fan byte is not owned by ThinkFan or BIOS. Close competing tools and restore BIOS control.");

                if (_mode == FanMode.Bios) return false;
                if (_blocking is not null) return false;
                if (_asserted.HasValue && _control != _asserted)
                {
                    _blocking = "Firmware or another tool changed the fan byte. ThinkFan stopped controlling it.";
                    return false;
                }
                if (snapshot.MaxTemperature >= CriticalC)
                {
                    _blocking = $"EC temperature reached {CriticalC} °C. Firmware cooling takes over.";
                    return false;
                }
                if (_asserted is > 0 && snapshot.FanRpm < 400)
                {
                    _rpmLowSince ??= Now;
                    if (Now - _rpmLowSince >= TimeSpan.FromSeconds(5))
                    {
                        _blocking = "Fan RPM remained too low after spin-up. Firmware cooling takes over.";
                        return false;
                    }
                }
                else _rpmLowSince = null;
                if (!HasLease || !options.EnableWrites) return false;

                var level = _mode == FanMode.Manual
                    ? _manualLevel
                    : FanCurvePolicy.EvaluateEcLevel(
                        _curves.GetValueOrDefault(_profile, FanCurvePolicy.Defaults[_profile]),
                        snapshot.MaxTemperature!.Value,
                        _asserted);
                if (_asserted == level)
                {
                    fan.RefreshWatchdog(options.KernelWatchdogTimeout);
                    return true;
                }
                // A process may have appeared since the sample. Any failure now leaves no new takeover.
                _blocking = Conflict();
                if (_blocking is null && fan.ReadControl().Value != _control)
                    _blocking = "The fan byte changed during validation. No new level was written.";
                if (_blocking is not null || !HasLease || !Valid) return false;
                _attempted = level; // Write may have landed even if its acknowledge/read-back fails.
                fan.SetControl(FanLevel.FromRaw((byte)level));
                _control = _asserted = level;
                _attempted = null;
                _restoreAttempts = 0;
                fan.RefreshWatchdog(options.KernelWatchdogTimeout);
                return true;
            });
            if (apply) return true;
            if (_mode != FanMode.Bios) Release(_blocking ?? "Control lease or fresh telemetry unavailable", attempt: true);
            else if (Pending) TryRestore();
            return false;
        }
        catch (Exception ex)
        {
            if (allowTransientReadRetry &&
                ex is EcTimeoutException or EcBusyException &&
                _attempted is null &&
                _mode != FanMode.Bios &&
                Valid &&
                ++_consecutiveReadFailures < options.MaxConsecutiveReadFailures)
            {
                report?.Invoke($"Transient EC read failure ({_consecutiveReadFailures}/{options.MaxConsecutiveReadFailures}): {ex.Message}");
                return true;
            }

            _consecutiveReadFailures = 0;
            _sample = null;
            _control = null;
            _blocking = $"EC telemetry/control failed: {ex.Message}";
            Release(_blocking, attempt: true);
            return false;
        }
    }

    private void CheckExpiry()
    {
        if (_mode != FanMode.Bios && !HasLease)
        {
            _heartbeat = null;
            Release("Heartbeat expired", attempt: true);
        }
    }

    private void Release(string why, bool attempt, bool quietIfIdle = false)
    {
        var active = _mode != FanMode.Bios || Pending;
        _mode = FanMode.Bios;
        _rpmLowSince = null;
        _consecutiveReadFailures = 0;
        if (active || !quietIfIdle)
        {
            if (_fault != why) report?.Invoke(why);
            _fault = why;
        }
        if (attempt && Pending) TryRestore();
    }

    private void TryRestore()
    {
        if (!options.EnableWrites || !Pending) return;
        try
        {
            var conflict = Conflict();
            WithEc(() =>
            {
                int? current;
                try { current = fan.ReadControl().Value; }
                catch { current = null; }
                _control = current;
                if (current == 0x80)
                {
                    ConfirmRestore();
                    return true;
                }
                // Don't overwrite an observed third-party setting. If the read failed, still
                // attempt BIOS when no competing process is known (our write may still be active).
                if (current.HasValue && current != _asserted && current != _attempted)
                {
                    _asserted = _attempted = null;
                    _fault = "Another writer owns the fan; BIOS hand-back was not confirmed. No further writes.";
                    report?.Invoke(_fault);
                    return false;
                }
                if (_restoreAttempts >= (conflict is null ? 3 : 1) || (conflict is not null && !current.HasValue))
                    return false;
                _restoreAttempts++;
                _control = null;
                if (!fan.HandToBios()) throw new IOException("EC did not read back 0x80.");
                _control = 0x80;
                ConfirmRestore();
                return true;
            });
        }
        catch (Exception ex)
        {
            _control = null;
            report?.Invoke($"BIOS hand-back not confirmed: {ex.Message}");
        }
    }

    private void ConfirmRestore()
    {
        _asserted = _attempted = null;
        _restoreAttempts = 0;
        fan.DisarmWatchdog();
        report?.Invoke("BIOS hand-back verified (0x80).");
    }

    private string? Conflict()
    {
        try { return detectConflict(); }
        catch (Exception ex) { return $"Cannot check for conflicting fan controllers: {ex.Message}"; }
    }

    private ErrorMessage Blocked() => new("control-blocked", _blocking ?? (_control == 0x80 && !Pending
        ? _fault : "BIOS hand-back or fan ownership is unconfirmed. Check the laptop before retrying.") ?? "Control is unavailable.");

    private T WithEc<T>(Func<T> action) => fan.RunExclusive(action);
}
