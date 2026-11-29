using ThinkFan.Core.Ec;
using ThinkFan.Core.Hardware;

namespace ThinkFan.WriteTest;

/// <summary>
/// The one write that must always happen: put 0x80 back in 0x2F so the EC's own curve owns the fan.
/// </summary>
/// <remarks>
/// <para>Called from three places, all of which can race: the runner's <c>finally</c>, a
/// <see cref="Console.CancelKeyPress"/> handler, and <see cref="AppDomain.ProcessExit"/>. The lock
/// serialises them, and <see cref="IsClosed"/> latches so a handler that fires after the run
/// finished cannot start a second (possibly failing) write over the EC.</para>
/// <para>The write is retried because Intel DTT or LENOVO LITSSVC can overwrite 0x2F between our
/// write and the read-back (fancontrol/fanstuff.cpp:431-462 is TPFC's own five-attempt loop). Every
/// attempt is verified by reading the register back; success means the EC confirmed 0x80.</para>
/// <para>It never throws. This runs on a process-exit path where an exception would either crash
/// the exit or mask the real failure, and an unconfirmed hand-back is recorded instead.</para>
/// </remarks>
public sealed class HandBackController
{
    private readonly ThinkPadFan _fan;
    private readonly Action<TimeSpan> _sleep;
    private readonly TimeSpan _retryDelay;
    private readonly int _attempts;
    private readonly object _sync = new();

    private bool _closed;
    private bool? _confirmed;

    /// <summary>Creates the controller over an open fan.</summary>
    /// <param name="fan">Fan to hand back.</param>
    /// <param name="sleep">Delay hook (injected in tests).</param>
    /// <param name="attempts">Write attempts, each verified by a read-back.</param>
    /// <param name="retryDelay">Delay between attempts.</param>
    public HandBackController(
        ThinkPadFan fan,
        Action<TimeSpan>? sleep = null,
        int attempts = 3,
        TimeSpan? retryDelay = null)
    {
        _fan = fan ?? throw new ArgumentNullException(nameof(fan));
        _sleep = sleep ?? (delay =>
        {
            if (delay > TimeSpan.Zero) Thread.Sleep(delay);
        });
        _attempts = Math.Max(1, attempts);
        _retryDelay = retryDelay ?? TimeSpan.FromMilliseconds(200);
    }

    /// <summary>True once the hand-back has been attempted and latched; further calls are no-ops.</summary>
    public bool IsClosed
    {
        get { lock (_sync) return _closed; }
    }

    /// <summary>Whether the last hand-back was confirmed; null before it ran.</summary>
    public bool? Confirmed
    {
        get { lock (_sync) return _confirmed; }
    }

    /// <summary>Number of 0x80 writes actually attempted across all calls.</summary>
    public int AttemptCount { get; private set; }

    /// <summary>
    /// Writes 0x80 and verifies it, at most once per process. Safe to call from any thread and from
    /// a signal/exit handler: it never throws and never blocks longer than the retry budget.
    /// </summary>
    /// <returns>True when the EC confirmed 0x80; false when the writes failed or never ran.</returns>
    public bool Ensure()
    {
        lock (_sync)
        {
            // Already done (or a handler got here first): report the recorded result, do not write again.
            if (_closed) return _confirmed == true;

            _closed = true;

            for (var attempt = 1; attempt <= _attempts; attempt++)
            {
                AttemptCount = attempt;

                try
                {
                    // TrySetControl writes 0x80 and compares the read-back with the requested level,
                    // so a true return already means "the EC confirmed BIOS mode".
                    if (!_fan.TrySetControl(FanLevel.BiosAuto))
                    {
                        if (attempt < _attempts) _sleep(_retryDelay);
                        continue;
                    }

                    // Confirm once more with a plain read: the retry loop above could in principle
                    // have raced a writer that put our byte back right after the verify.
                    var actual = _fan.ReadControl();
                    if (actual.IsBiosAuto)
                    {
                        _confirmed = true;
                        return true;
                    }

                    if (attempt < _attempts) _sleep(_retryDelay);
                }
                catch (Exception)
                {
                    // TrySetControl reads the select register (0x31) before writing 0x2F, so a bus
                    // that can still write but no longer read fails there — exactly the EC-fault
                    // case that most needs the hand-back. Fall through to one bare write.
                    _confirmed = TryBareWrite();
                    if (_confirmed == true) return true;

                    if (attempt < _attempts) _sleep(_retryDelay);
                }
            }

            _confirmed = false;
            return false;
        }
    }

    /// <summary>
    /// Last resort: write 0x80 straight to 0x2F with no select read and no verification beyond a
    /// best-effort read-back. Used when the normal path cannot even read the bus. Never throws.
    /// </summary>
    private bool? TryBareWrite()
    {
        try
        {
            _fan.Transport.WriteByte(EcRegisters.FanControl, FanLevel.BiosAuto.Raw);

            try
            {
                return _fan.Transport.ReadByte(EcRegisters.FanControl) == FanLevel.BiosAuto.Raw;
            }
            catch (Exception)
            {
                // The write itself did not throw; 0x80 is the firmware's power-on default, so an
                // unreadable verification is still a reasonable state to leave the fan in.
                return false;
            }
        }
        catch (Exception)
        {
            return false;
        }
    }
}
