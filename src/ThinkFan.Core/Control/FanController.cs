using ThinkFan.Core.Curves;
using ThinkFan.Core.Ec;
using ThinkFan.Core.Hardware;
using ThinkFan.Core.Profiles;
using ThinkFan.Core.Safety;

namespace ThinkFan.Core.Control;

/// <summary>Everything the UI needs after one control cycle.</summary>
/// <param name="Snapshot">Latest EC snapshot (null when the read failed).</param>
/// <param name="Mode">Current mode.</param>
/// <param name="ProfileId">Active profile id.</param>
/// <param name="Owner">Who owns the fan.</param>
/// <param name="AppliedLevel">Level written this cycle, when a write happened.</param>
/// <param name="Reason">Curve decision reason, for the status text.</param>
/// <param name="Error">Non-null when the cycle failed.</param>
public sealed record ControlCycleResult(
    EcSnapshot? Snapshot,
    FanMode Mode,
    string ProfileId,
    FanOwner Owner,
    FanLevel? AppliedLevel,
    CurveDecisionReason? Reason,
    Exception? Error)
{
    /// <summary>True when the cycle completed without an EC failure.</summary>
    public bool Ok => Error is null;
}

/// <summary>
/// The main control loop body: read the EC, pick a level for the current mode, and let the safety
/// controller write it (with the failsafe and watchdog applied).
/// </summary>
/// <remarks>
/// Mode semantics follow TPFanCtrl2 2.3.3's <c>HandleData</c> switch (fancontrol/fanstuff.cpp:241-303):
/// <list type="bullet">
/// <item><b>BIOS (1)</b> — keep writing 0x80 whenever the register is not already 0x80
/// (fanstuff.cpp:264-265), so something that took the fan away is corrected.</item>
/// <item><b>Smart (2)</b> — <c>SmartControl()</c>: the curve decides (fanstuff.cpp:268-270, :317-404).</item>
/// <item><b>Manual (3)</b> — hold a fixed level (fanstuff.cpp:272-302), and leave manual mode when the
/// temperature passes the exit threshold (fanstuff.cpp:307-308).</item>
/// </list>
/// The controller is clock-injected so tests can drive hours of simulated time instantly.
/// </remarks>
public sealed class FanController
{
    private readonly ThinkPadFan _fan;
    private readonly SafetyController _safety;
    private readonly CurveEngine _curve;
    private readonly FanControllerOptions _options;

    private FanProfile _profile;
    private CurveDecision _lastDecision;

    /// <summary>Creates the controller.</summary>
    public FanController(ThinkPadFan fan, FanProfile profile, FanControllerOptions? options = null)
    {
        _fan = fan ?? throw new ArgumentNullException(nameof(fan));
        _profile = profile ?? throw new ArgumentNullException(nameof(profile));
        _options = options ?? new FanControllerOptions();

        _profile.Validate();
        _curve = new CurveEngine(_profile.ToCurve(), _options.CurveOptions);
        _safety = new SafetyController(fan, _options.SafetyOptions);
    }

    /// <summary>Safety controller (exposed for status and tests).</summary>
    public SafetyController Safety => _safety;

    /// <summary>Current mode.</summary>
    public FanMode Mode { get; private set; } = FanMode.Bios;

    /// <summary>Active profile.</summary>
    public FanProfile Profile => _profile;

    /// <summary>Level chosen by the curve in the last Smart cycle.</summary>
    public FanLevel? CurveLevel => _curve.CurrentLevel;

    /// <summary>Fixed level used in Manual mode.</summary>
    public FanLevel ManualLevel { get; set; } = FanLevel.Level3;

    /// <summary>Switches mode, writing the appropriate level straight away.</summary>
    public void SetMode(FanMode mode)
    {
        if (Mode == mode) return;

        Mode = mode;
        _curve.Reset();

        switch (mode)
        {
            case FanMode.Bios:
                _safety.HandBack(SafetyExitReason.Shutdown);
                break;

            case FanMode.Manual:
                _safety.Assert(ManualLevel);
                break;

            case FanMode.Smart:
                // The next cycle picks the curve level; nothing to write yet.
                break;
        }
    }

    /// <summary>Changes the active profile, keeping the current level to avoid a write storm.</summary>
    public void SetProfile(FanProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        profile.Validate();

        _profile = profile;
        _curve.SetCurve(profile.ToCurve());
    }

    /// <summary>Runs one control cycle.</summary>
    /// <param name="now">Current time.</param>
    /// <param name="temperatureOverride">Control temperature to use instead of the EC's maximum (tests).</param>
    public ControlCycleResult RunCycle(TimeSpan now, double? temperatureOverride = null)
    {
        EcSnapshot snapshot;
        try
        {
            snapshot = _fan.ReadSnapshot();
        }
        catch (EcTransportException ex)
        {
            return new ControlCycleResult(null, Mode, _profile.Id, _safety.Owner, null, null, ex);
        }

        var temperature = temperatureOverride ?? snapshot.MaxTemperature ?? _options.FallbackTemperatureC;

        // Failsafe first: it overrides the mode entirely.
        if (_safety.Observe(temperature))
        {
            return new ControlCycleResult(snapshot, Mode, _profile.Id, _safety.Owner,
                _safety.AssertedLevel, CurveDecisionReason.Initial, null);
        }

        FanLevel? applied = null;
        CurveDecisionReason? reason = null;

        switch (Mode)
        {
            case FanMode.Bios:
                if (!snapshot.BiosOwnsFan)
                    applied = _safety.Assert(FanLevel.BiosAuto, temperature);
                reason = CurveDecisionReason.Hold;
                break;

            case FanMode.Smart:
            {
                var decision = _curve.Evaluate(temperature, now);
                _lastDecision = decision;
                reason = decision.Reason;

                var target = ClampToProfile(decision.Level);
                if (decision.Changed || snapshot.Control != target)
                {
                    applied = _safety.Assert(target, temperature);
                }
                break;
            }

            case FanMode.Manual:
                if (snapshot.Control != ManualLevel)
                    applied = _safety.Assert(ManualLevel, temperature);
                reason = CurveDecisionReason.Hold;

                // TPFC leaves manual mode once the temperature passes ManModeExit
                // (fancontrol/fanstuff.cpp:307-308, TPFanControl.ini:48-55).
                if (_options.ManualExitTemperatureC is { } exit && temperature > exit)
                    Mode = FanMode.Smart;
                break;
        }

        return new ControlCycleResult(snapshot, Mode, _profile.Id, _safety.Owner, applied, reason, null);
    }

    /// <summary>Watchdog tick; call between cycles.</summary>
    public bool Tick() => _safety.Tick();

    /// <summary>Hands the fan to the BIOS. Call from dispose, exit and service stop.</summary>
    public bool HandBack(SafetyExitReason reason = SafetyExitReason.Shutdown) => _safety.HandBack(reason);

    /// <summary>Last curve decision, for diagnostics.</summary>
    public CurveDecision LastDecision => _lastDecision;

    private FanLevel ClampToProfile(FanLevel level)
    {
        if (level < _profile.Floor) return _profile.Floor;
        if (level > _profile.Ceiling) return _profile.Ceiling;
        return level;
    }
}

/// <summary>Knobs for <see cref="FanController"/>.</summary>
public sealed class FanControllerOptions
{
    /// <summary>Curve engine options.</summary>
    public CurveEngineOptions CurveOptions { get; init; } = new();

    /// <summary>Safety options.</summary>
    public SafetyOptions SafetyOptions { get; init; } = new();

    /// <summary>
    /// Temperature used when every sensor reports absent. 45 °C keeps the fan at a low level rather
    /// than stopping it blindly when the EC gives no reading at all.
    /// </summary>
    public double FallbackTemperatureC { get; init; } = 45;

    /// <summary>
    /// Temperature above which Manual mode reverts to Smart, mirroring TPFanControl's
    /// <c>ManModeExit</c> (TPFanControl.ini:48-55, default 80). Null disables the exit.
    /// </summary>
    public double? ManualExitTemperatureC { get; init; } = 80;
}
