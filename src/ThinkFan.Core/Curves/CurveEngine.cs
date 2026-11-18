using ThinkFan.Core.Ec;

namespace ThinkFan.Core.Curves;

/// <summary>Behaviour knobs for <see cref="CurveEngine"/>.</summary>
public sealed class CurveEngineOptions
{
    /// <summary>
    /// Highest level change applied in one evaluation. TPFanCtrl2 jumps straight to the target
    /// (fancontrol/fanstuff.cpp:356-401); jumping spin-ups are loud and hammer the EC with writes,
    /// so this engine steps at most <see cref="MaxStepPerEvaluation"/> levels per call.
    /// </summary>
    public int MaxStepPerEvaluation { get; init; } = 2;

    /// <summary>
    /// When true, stepping <i>down</i> is limited to one level per evaluation regardless of
    /// <see cref="MaxStepPerEvaluation"/>, so the fan spools down gently.
    /// </summary>
    public bool RampDownOneStepAtATime { get; init; } = true;

    /// <summary>
    /// Minimum time between level changes. TPFC's cycle timer is <c>Cycle=5</c> seconds
    /// (TPFanControl.ini:82-84); this guards against a jittery sensor causing write storms.
    /// </summary>
    public TimeSpan MinTimeBetweenChanges { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// When the temperature is below the curve's first step, request <see cref="FanLevel.Off"/>.
    /// TPFC's first level is the "turn off" temperature (TPFanControl.ini:222-225).
    /// </summary>
    public bool AllowOff { get; init; } = true;
}

/// <summary>Why the engine produced a level.</summary>
public enum CurveDecisionReason
{
    /// <summary>First evaluation, or after a reset: the curve target is applied directly.</summary>
    Initial,

    /// <summary>No change: the current level is still correct.</summary>
    Hold,

    /// <summary>Inside a hysteresis band, so the previous level is kept.</summary>
    Hysteresis,

    /// <summary>A level change is pending but <see cref="CurveEngineOptions.MinTimeBetweenChanges"/> has not elapsed.</summary>
    RampDelay,

    /// <summary>Stepping towards the target, limited by the per-evaluation step cap.</summary>
    Ramping,

    /// <summary>The curve target was reached.</summary>
    Steady,

    /// <summary>Temperature below the first curve step: fan off.</summary>
    BelowCurve,
}

/// <summary>Result of one <see cref="CurveEngine.Evaluate"/> call.</summary>
/// <param name="Level">Level to apply.</param>
/// <param name="Reason">Why.</param>
/// <param name="Changed">True when <paramref name="Level"/> differs from the previous output.</param>
/// <param name="TemperatureC">Temperature the decision was made from.</param>
/// <param name="CurveTarget">Level the raw curve asked for, before hysteresis/smoothing.</param>
public readonly record struct CurveDecision(
    FanLevel Level,
    CurveDecisionReason Reason,
    bool Changed,
    double TemperatureC,
    FanLevel CurveTarget);

/// <summary>
/// Turns a <see cref="FanCurve"/> plus a temperature into a fan level, with the hysteresis
/// behaviour of TPFanCtrl2 2.3.3 and an added ramp smoother.
/// </summary>
/// <remarks>
/// <para>
/// Hysteresis is TPFC's exact rule (fancontrol/fanstuff.cpp:374-401):
/// </para>
/// <list type="bullet">
/// <item>going <b>up</b> into a step requires <c>temp &gt;= step.temp + step.hystUp</c>,</item>
/// <item>going <b>down</b> out of a step requires <c>temp &lt;= step.temp - step.hystDown</c>,</item>
/// <item>the very first application ignores hysteresis (<c>LastSmartLevel &lt; 0</c>, fanstuff.cpp:384-388).</item>
/// </list>
/// <para>
/// TPFC implements that by scanning upward for the hottest step the temperature reaches whose
/// level is not below the current one, then scanning downward for the first cooler step
/// (fanstuff.cpp:356-372). This engine keeps the same two scans so behaviour on the same
/// <c>Level=</c> list is comparable, and adds <see cref="CurveEngineOptions.MaxStepPerEvaluation"/>
/// so a jump from level 0 to 7 takes several evaluations instead of one EC write storm.
/// </para>
/// </remarks>
public sealed class CurveEngine
{
    private readonly CurveEngineOptions _options;
    private FanCurve _curve;
    private FanLevel? _current;
    private int _currentStepIndex = -1;
    private TimeSpan _lastChangeAt = TimeSpan.MinValue;

    /// <summary>Creates an engine over a curve.</summary>
    public CurveEngine(FanCurve curve, CurveEngineOptions? options = null)
    {
        _curve = curve ?? throw new ArgumentNullException(nameof(curve));
        _options = options ?? new CurveEngineOptions();
    }

    /// <summary>Curve in use.</summary>
    public FanCurve Curve => _curve;

    /// <summary>Last level produced, or null before the first evaluation.</summary>
    public FanLevel? CurrentLevel => _current;

    /// <summary>Index of the step currently held, -1 when below the curve/off.</summary>
    public int CurrentStepIndex => _currentStepIndex;

    /// <summary>
    /// Swaps in a different curve without losing the current level (so a profile change does not
    /// cause a write storm).
    /// </summary>
    public void SetCurve(FanCurve curve)
    {
        _curve = curve ?? throw new ArgumentNullException(nameof(curve));
        _currentStepIndex = _current is null ? -1 : _curve.StepIndexFor(LastTemperature);
        _lastChangeAt = TimeSpan.MinValue;
    }

    /// <summary>Forgets state; the next evaluation is treated as the first one.</summary>
    public void Reset()
    {
        _current = null;
        _currentStepIndex = -1;
        _lastChangeAt = TimeSpan.MinValue;
        LastTemperature = double.NaN;
    }

    private double LastTemperature { get; set; } = double.NaN;

    /// <summary>
    /// Evaluates the curve at <paramref name="temperatureC"/> and returns the level to apply.
    /// </summary>
    /// <param name="temperatureC">Control temperature (TPFC uses the hottest valid sensor).</param>
    /// <param name="now">Current time; drives the minimum-change-interval rule.</param>
    public CurveDecision Evaluate(double temperatureC, TimeSpan now)
    {
        if (double.IsNaN(temperatureC))
            throw new ArgumentOutOfRangeException(nameof(temperatureC), "Temperature must be a number.");

        LastTemperature = temperatureC;

        var curveTarget = _curve.LevelFor(temperatureC);
        if (!_options.AllowOff && curveTarget < _curve.MinPoint.Level)
            curveTarget = _curve.MinPoint.Level;

        var first = _current is null;

        if (first)
        {
            var initialIndex = _curve.StepIndexFor(temperatureC);
            _current = curveTarget;
            _currentStepIndex = initialIndex;
            _lastChangeAt = now;
            return new CurveDecision(curveTarget, CurveDecisionReason.Initial, true, temperatureC, curveTarget);
        }

        var current = _current!.Value;

        var desired = ResolveWithHysteresis(temperatureC, current, out var held);

        if (held)
            return new CurveDecision(current, CurveDecisionReason.Hysteresis, false, temperatureC, curveTarget);

        if (desired == current)
            return new CurveDecision(current, CurveDecisionReason.Hold, false, temperatureC, curveTarget);

        if (_lastChangeAt != TimeSpan.MinValue && now - _lastChangeAt < _options.MinTimeBetweenChanges)
            return new CurveDecision(current, CurveDecisionReason.RampDelay, false, temperatureC, curveTarget);

        var stepped = StepTowards(current, desired);
        var changed = stepped != current;

        if (changed)
        {
            _current = stepped;
            _lastChangeAt = now;
            _currentStepIndex = _curve.StepIndexFor(temperatureC);
        }

        var reason = !changed
            ? CurveDecisionReason.Steady
            : stepped == desired ? CurveDecisionReason.Steady : CurveDecisionReason.Ramping;

        return new CurveDecision(stepped, reason, changed, temperatureC, curveTarget);
    }

    /// <summary>
    /// TPFC's hysteresis rule, ported step for step from fancontrol/fanstuff.cpp:349-401.
    /// </summary>
    /// <remarks>
    /// TPFC scans upward for the hottest step the temperature reaches whose level is not below the
    /// current one; if there is none it scans downward for the first step whose level is below the
    /// current one. A level change is then allowed only if the temperature has left the hysteresis
    /// band of the target step, and the direction is decided by comparing the temperature with the
    /// step currently held (<c>LastSmartLevel</c>). Three details are easy to get wrong and are
    /// preserved here because they define the observable behaviour:
    /// <list type="number">
    /// <item>No downward candidate means <b>hold</b>, not "turn off": TPFC leaves
    /// <c>newfanctrl == -1</c> and does nothing (fanstuff.cpp:364-401).</item>
    /// <item>Hysteresis is skipped on the very first application after a mode change
    /// (<c>LastSmartLevel &lt; 0</c>, fanstuff.cpp:384-388).</item>
    /// <item>With <c>hystUp == 0</c> and <c>hystDown == 0</c> the band is empty, so a change is
    /// always allowed (fanstuff.cpp:390-397).</item>
    /// </list>
    /// </remarks>
    private FanLevel ResolveWithHysteresis(double temperatureC, FanLevel current, out bool held)
    {
        held = false;

        // Upward scan: hottest step reached whose level is not below the current one.
        // <c>if (temp &gt;= step.temp &amp;&amp; step.fan &gt;= fanctrl)</c> -- fanstuff.cpp:356-361.
        var upIndex = -1;
        for (var i = 0; i < _curve.Points.Count; i++)
        {
            var point = _curve.Points[i];
            if (temperatureC >= point.TemperatureC && point.Level >= current) upIndex = i;
        }

        if (upIndex < 0)
        {
            // Downward scan: first step whose level is below the current one.
            // <c>if (temp &lt;= step.temp &amp;&amp; step.fan &lt; fanctrl)</c> -- fanstuff.cpp:364-372.
            for (var i = 0; i < _curve.Points.Count; i++)
            {
                var point = _curve.Points[i];
                if (temperatureC > point.TemperatureC || point.Level >= current) continue;

                // The fan may only leave the current level once the temperature is below the
                // current step's temperature minus its hystDown (fanstuff.cpp:390-393).
                if (IsInsideHysteresis(temperatureC, current, point))
                {
                    held = true;
                    return current;
                }

                return point.Level;
            }

            // No lower step applies (fanstuff.cpp:364-401 leaves newfanctrl at -1): hold.
            held = true;
            return current;
        }

        var target = _curve.Points[upIndex];
        if (target.Level == current) return current;

        if (IsInsideHysteresis(temperatureC, current, target))
        {
            held = true;
            return current;
        }

        return target.Level;
    }

    /// <summary>
    /// True when the temperature is still inside the band that guards the move between the step
    /// currently held and <paramref name="target"/> (fanstuff.cpp:390-397).
    /// </summary>
    private bool IsInsideHysteresis(double temperatureC, FanLevel current, CurvePoint target)
    {
        // First application after a mode change: TPFC ignores hysteresis entirely
        // (<c>if (this-&gt;LastSmartLevel &lt; 0)</c>, fanstuff.cpp:384).
        if (_currentStepIndex < 0) return false;

        var heldPoint = _curve.Points[Math.Min(_currentStepIndex, _curve.Points.Count - 1)];

        if (temperatureC < heldPoint.TemperatureC)
        {
            // Cooling: need temp <= target.temp - target.hystDown.
            return temperatureC > target.TemperatureC - target.HysteresisDownC;
        }

        // Rising (or level: compare against the target's own band): need temp >= target.temp + hystUp.
        return temperatureC < target.TemperatureC + target.HysteresisUpC;
    }

    private FanLevel StepTowards(FanLevel current, FanLevel target)
    {
        if (target > current)
        {
            var steps = Math.Max(1, _options.MaxStepPerEvaluation);
            var next = Math.Min(current.Index + steps, target.Index);
            return next >= target.Index ? target : FanLevel.FromIndex(next);
        }

        var downSteps = _options.RampDownOneStepAtATime ? 1 : Math.Max(1, _options.MaxStepPerEvaluation);
        var lower = Math.Max(current.Index - downSteps, target.Index);
        return lower <= target.Index ? target : FanLevel.FromIndex(lower);
    }

    private static FanLevel Max(FanLevel a, FanLevel b) => a >= b ? a : b;
}
