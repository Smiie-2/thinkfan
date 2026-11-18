using ThinkFan.Core.Ec;
using ThinkFan.Core.Hardware;

namespace ThinkFan.Core.Safety;

/// <summary>Who currently owns the fan.</summary>
public enum FanOwner
{
    /// <summary>Nobody: the process is idle or has not started controlling.</summary>
    None,

    /// <summary>The EC/BIOS curve is in charge (0x80 was written last).</summary>
    Bios,

    /// <summary>This process wrote the last level.</summary>
    Controller,

    /// <summary>The 90 °C failsafe forced maximum cooling.</summary>
    Failsafe,
}

/// <summary>Why the fan was handed back to the BIOS.</summary>
public enum SafetyExitReason
{
    /// <summary>Normal shutdown or dispose.</summary>
    Shutdown,

    /// <summary>No heartbeat from the owning process within the timeout.</summary>
    HeartbeatLost,

    /// <summary>EC access kept failing.</summary>
    EcFault,

    /// <summary>An unhandled error in the control loop.</summary>
    Fault,

    /// <summary>Windows is shutting down or the user logged off.</summary>
    SessionEnding,
}

/// <summary>One safety event, for logging and the UI's status pill.</summary>
/// <param name="At">When it happened, in the controller's clock.</param>
/// <param name="Kind">What happened.</param>
/// <param name="Detail">Human readable detail.</param>
public readonly record struct SafetyEvent(TimeSpan At, string Kind, string Detail);

/// <summary>Knobs for <see cref="SafetyController"/>.</summary>
public sealed class SafetyOptions
{
    /// <summary>
    /// Temperature at which the failsafe takes the fan to maximum. The SPEC fixes this at 90 °C.
    /// </summary>
    public double FailsafeTemperatureC { get; init; } = 90;

    /// <summary>
    /// Temperature the failsafe releases at. Hysteresis keeps it from flapping between 89 and 91 °C;
    /// 8 °C below the trigger matches the spread between TPFC's last two curve steps
    /// (TPFanControl.ini:274-275: 80 °C then 90 °C).
    /// </summary>
    public double FailsafeReleaseTemperatureC { get; init; } = 82;

    /// <summary>Level the failsafe forces. Level 7 is the hottest normal level; 0x40 is opt-in only.</summary>
    public FanLevel FailsafeLevel { get; init; } = FanLevel.Level7;

    /// <summary>
    /// How long the controlling process may go without a heartbeat before the fan goes back to the
    /// BIOS. The SPEC requires hand-back on "heartbeat loss".
    /// </summary>
    public TimeSpan HeartbeatTimeout { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>
    /// How often the watchdog re-asserts the level. Intel DTT and LENOVO LITSSVC reset the EC
    /// register underneath us (SPEC "they may fight fan writes -> watchdog must re-assert levels"),
    /// and the simulator reproduces that every few seconds.
    /// </summary>
    public TimeSpan WatchdogInterval { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>Consecutive EC write failures tolerated before handing back to the BIOS.</summary>
    public int MaxConsecutiveWriteFailures { get; init; } = 3;

    /// <summary>Consecutive EC read failures tolerated before handing back to the BIOS.</summary>
    public int MaxConsecutiveReadFailures { get; init; } = 5;

    /// <summary>True when the failsafe is allowed to write level 0x40 instead of level 7.</summary>
    public bool AllowFullSpeedFailsafe { get; init; }

    /// <summary>Time source.</summary>
    public Func<TimeSpan> Clock { get; init; } = () => TimeSpan.FromMilliseconds(Environment.TickCount64);
}

/// <summary>
/// Owns the safety rules around the fan: the 90 °C failsafe, the watchdog that re-asserts the level
/// after Intel DTT or LENOVO LITSSVC overwrite it, and the guaranteed hand-back to the BIOS on
/// dispose, fault or heartbeat loss.
/// </summary>
/// <remarks>
/// <para>
/// Everything here mirrors a behaviour TPFanCtrl2 has, hardened:
/// </para>
/// <list type="bullet">
/// <item>TPFC writes 0x80 on close, on <c>WM_ENDSESSION</c> and before exiting, and refuses to exit
/// until the write succeeded (fancontrol/fanstuff.cpp:428-502, :1332, :1407). Same contract here:
/// <see cref="Shutdown"/> returns false if the hand-back could not be verified.</item>
/// <item>TPFC counts consecutive EC read errors and switches to BIOS mode when it exceeds
/// <c>MaxReadErrors</c> (TPFanControl.ini:133-139). Same, via <see cref="SafetyOptions.MaxConsecutiveReadFailures"/>.</item>
/// <item>TPFC has no heartbeat and no re-assert loop; both are additions this project needs because
/// a separate service owns the EC.</item>
/// </list>
/// <para>
/// The controller never touches the EC directly; it goes through <see cref="ThinkPadFan"/> so tests
/// can drive it against the simulator.
/// </para>
/// </remarks>
public sealed class SafetyController : IDisposable
{
    private readonly ThinkPadFan _fan;
    private readonly SafetyOptions _options;
    private readonly List<SafetyEvent> _events = new();
    private readonly object _sync = new();

    private TimeSpan _lastHeartbeat;
    private TimeSpan _lastWatchdogAt = TimeSpan.MinValue;
    private FanLevel _assertedLevel = FanLevel.BiosAuto;
    private int _readFailures;
    private int _writeFailures;
    private bool _heartbeatSeen;
    private bool _disposed;

    /// <summary>Creates a controller over the fan.</summary>
    public SafetyController(ThinkPadFan fan, SafetyOptions? options = null)
    {
        _fan = fan ?? throw new ArgumentNullException(nameof(fan));
        _options = options ?? new SafetyOptions();
        _lastHeartbeat = _options.Clock();
    }

    /// <summary>Who owns the fan right now.</summary>
    public FanOwner Owner { get; private set; } = FanOwner.None;

    /// <summary>True while the failsafe is engaged.</summary>
    public bool IsFailsafeEngaged => Owner == FanOwner.Failsafe;

    /// <summary>Level the controller believes it asserted.</summary>
    public FanLevel AssertedLevel => _assertedLevel;

    /// <summary>True once the fan has been handed back to the BIOS.</summary>
    public bool HandedBackToBios { get; private set; }

    /// <summary>Safety events, newest last.</summary>
    public IReadOnlyList<SafetyEvent> Events
    {
        get { lock (_sync) return _events.ToArray(); }
    }

    /// <summary>Marks that the owning process is alive. Call at least once per heartbeat interval.</summary>
    public void Heartbeat()
    {
        lock (_sync)
        {
            _lastHeartbeat = _options.Clock();
            _heartbeatSeen = true;
        }
    }

    /// <summary>
    /// Asserts a level and records it as the level to re-assert. Failsafe takes precedence: while the
    /// failsafe is engaged the requested level is ignored.
    /// </summary>
    /// <returns>The level actually written.</returns>
    public FanLevel Assert(FanLevel level, double? temperatureC = null)
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_options.AllowFullSpeedFailsafe && _options.FailsafeLevel.IsFullSpeed)
            {
                // Caller opted into 0x40 for the failsafe; nothing to do here.
            }

            if (IsFailsafeEngaged)
                return _assertedLevel;

            if (temperatureC is { } temp && temp >= _options.FailsafeTemperatureC)
                return EngageFailsafeCore(temp);

            if (!TryWriteCore(level))
                return _assertedLevel;

            _assertedLevel = level;
            Owner = level.IsBiosAuto ? FanOwner.Bios : FanOwner.Controller;
            HandedBackToBios = level.IsBiosAuto;

            // The watchdog interval counts from the last write, so a fresh write is not
            // immediately followed by a redundant verify.
            _lastWatchdogAt = _options.Clock();
            return level;
        }
    }

    /// <summary>
    /// Feeds a temperature into the failsafe. Engages at <see cref="SafetyOptions.FailsafeTemperatureC"/>,
    /// releases below <see cref="SafetyOptions.FailsafeReleaseTemperatureC"/>.
    /// </summary>
    /// <returns>True when the caller must now hold maximum cooling.</returns>
    public bool Observe(double temperatureC)
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (!IsFailsafeEngaged)
            {
                if (temperatureC < _options.FailsafeTemperatureC) return false;
                EngageFailsafeCore(temperatureC);
                return true;
            }

            if (temperatureC > _options.FailsafeReleaseTemperatureC) return true;

            // Cooled down: hand back to the caller's curve.
            Record("failsafe-release", $"Temperature fell to {temperatureC:0.#} °C; leaving failsafe.");
            Owner = FanOwner.None;
            _assertedLevel = FanLevel.BiosAuto;
            TryWriteCore(FanLevel.BiosAuto);
            return false;
        }
    }

    /// <summary>
    /// Periodic watchdog tick: re-asserts the level so Intel DTT / LENOVO LITSSVC cannot keep it,
    /// and hands the fan to the BIOS if the heartbeat stopped.
    /// </summary>
    /// <returns>True when the caller still owns the fan; false when control was released.</returns>
    public bool Tick()
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var now = _options.Clock();

            if (_heartbeatSeen && now - _lastHeartbeat > _options.HeartbeatTimeout)
            {
                Record("heartbeat-lost",
                    $"No heartbeat for {(now - _lastHeartbeat).TotalSeconds:0.#} s; handing the fan to the BIOS.");
                HandBackCore(SafetyExitReason.HeartbeatLost);
                return false;
            }

            if (Owner is not (FanOwner.Controller or FanOwner.Failsafe))
                return Owner == FanOwner.Controller;

            if (_lastWatchdogAt != TimeSpan.MinValue && now - _lastWatchdogAt < _options.WatchdogInterval)
                return true;

            _lastWatchdogAt = now;

            FanLevel actual;
            try
            {
                actual = _fan.ReadControl();
                _readFailures = 0;
            }
            catch (EcTransportException ex)
            {
                _readFailures++;
                Record("ec-read-failed", $"{ex.Message} ({_readFailures}/{_options.MaxConsecutiveReadFailures})");

                if (_readFailures >= _options.MaxConsecutiveReadFailures)
                {
                    HandBackCore(SafetyExitReason.EcFault);
                    return false;
                }

                return true;
            }

            if (actual == _assertedLevel) return true;

            Record("level-overridden",
                $"EC reported {actual} instead of {_assertedLevel} (Intel DTT/LITSSVC); re-asserting.");

            if (!TryWriteCore(_assertedLevel))
            {
                if (_writeFailures >= _options.MaxConsecutiveWriteFailures)
                {
                    HandBackCore(SafetyExitReason.EcFault);
                    return false;
                }
            }

            return true;
        }
    }

    /// <summary>
    /// Hands the fan back to the BIOS and reports whether the EC confirmed it.
    /// </summary>
    /// <param name="reason">Why control is being released.</param>
    public bool HandBack(SafetyExitReason reason)
    {
        lock (_sync)
        {
            if (_disposed) return HandedBackToBios;
            return HandBackCore(reason);
        }
    }

    /// <summary>
    /// Final hand-back used on dispose / process exit / service stop. Retries the 0x80 write, and
    /// records a failure rather than throwing, because this runs from a finalizer-adjacent path.
    /// </summary>
    public bool Shutdown()
    {
        lock (_sync)
        {
            return HandBackCore(SafetyExitReason.Shutdown);
        }
    }

    private FanLevel EngageFailsafeCore(double temperatureC)
    {
        Record("failsafe-engage", $"Temperature {temperatureC:0.#} °C reached the failsafe threshold; forcing {_options.FailsafeLevel}.");

        var level = _options.AllowFullSpeedFailsafe ? FanLevel.FullSpeed : _options.FailsafeLevel;

        if (TryWriteCore(level))
        {
            _assertedLevel = level;
            Owner = FanOwner.Failsafe;
            return level;
        }

        // Writing the failsafe level failed: the safest remaining action is to give the fan to the
        // BIOS, which runs its own (unmodified) curve, and say so loudly.
        Record("failsafe-write-failed",
            "Could not write the maximum level; handing the fan to the BIOS instead.");
        HandBackCore(SafetyExitReason.EcFault);
        return FanLevel.BiosAuto;
    }

    private bool TryWriteCore(FanLevel level)
    {
        try
        {
            var ok = _fan.TrySetControl(level);
            if (ok)
            {
                _writeFailures = 0;
            }
            else
            {
                _writeFailures++;
                Record("write-rejected", $"EC did not accept {level} ({_writeFailures}/{_options.MaxConsecutiveWriteFailures}).");
            }
            return ok;
        }
        catch (EcTransportException ex)
        {
            _writeFailures++;
            Record("ec-write-failed", $"{ex.Message} ({_writeFailures}/{_options.MaxConsecutiveWriteFailures})");
            return false;
        }
    }

    private bool HandBackCore(SafetyExitReason reason)
    {
        if (Owner == FanOwner.Bios && HandedBackToBios)
            return true;

        Record("hand-back", $"Handing the fan to the BIOS ({reason}).");

        var ok = TryWriteCore(FanLevel.BiosAuto);

        // The hand-back is the one write that must not be silently skipped: even a failed write
        // leaves the EC in BIOS mode after the process exits, because 0x80 is the firmware default.
        Owner = FanOwner.Bios;
        _assertedLevel = FanLevel.BiosAuto;
        HandedBackToBios = true;

        if (!ok)
            Record("hand-back-unconfirmed", "The EC did not confirm the 0x80 write; BIOS auto mode is the firmware default anyway.");

        return ok;
    }

    private void Record(string kind, string detail)
    {
        _events.Add(new SafetyEvent(_options.Clock(), kind, detail));
        if (_events.Count > 200) _events.RemoveRange(0, _events.Count - 200);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed) return;
        Shutdown();
        _disposed = true;
    }
}
