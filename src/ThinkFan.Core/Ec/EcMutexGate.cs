namespace ThinkFan.Core.Ec;

/// <summary>
/// Cooperative lock over the ThinkPad EC, taken as a named system mutex so it is shared with
/// other processes talking to the same controller.
/// </summary>
/// <remarks>
/// Names come from <see cref="EcMutexNames"/>: the project's <c>Global\Access_EC</c> plus the
/// legacy <c>Access_Thinkpad_EC</c> that TPFanCtrl2 uses (TPFC 2.3.3 fancontrol/winstuff.h:53).
/// Both are acquired in a fixed order and released in reverse, so two implementations cannot
/// deadlock each other on the pair. Acquisition is re-entrant for the owning thread because the
/// fan model nests reads (select fan -> read two bytes) inside a single level write.
/// </remarks>
public sealed class EcMutexGate : IDisposable
{
    private readonly List<Mutex> _mutexes = new();
    private readonly object _sync = new();
    private int _ownerThreadId;
    private int _depth;
    private bool _disposed;

    /// <summary>Names actually locked (empty when mutex use is disabled).</summary>
    public IReadOnlyList<string> Names { get; }

    /// <summary>Creates the gate over the given mutex names.</summary>
    public EcMutexGate(IEnumerable<string> names)
    {
        Names = names.ToArray();
    }

    /// <summary>Creates a gate over the default names, or a no-op gate when <paramref name="enabled"/> is false.</summary>
    public static EcMutexGate Create(bool enabled = true, bool includeLegacy = true)
    {
        if (!enabled) return new EcMutexGate(Array.Empty<string>());

        var names = new List<string> { EcMutexNames.AccessEc };
        if (includeLegacy) names.Add(EcMutexNames.LegacyAccessThinkpadEc);
        return new EcMutexGate(names);
    }

    /// <summary>True when this gate locks nothing.</summary>
    public bool IsNoOp => Names.Count == 0;

    /// <summary>
    /// Takes (or re-enters) the lock.
    /// </summary>
    /// <param name="timeout">Budget for the whole acquisition.</param>
    /// <exception cref="EcBusyException">Another process or thread holds the controller.</exception>
    public void Acquire(TimeSpan timeout)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_sync)
        {
            var current = Environment.CurrentManagedThreadId;
            if (_depth > 0)
            {
                if (_ownerThreadId != current)
                    throw new EcBusyException("EC mutex is held by another thread in this process.");
                _depth++;
                return;
            }

            var deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;

            for (var i = 0; i < Names.Count; i++)
            {
                var acquired = false;
                try
                {
                    var mutex = GetOrCreate(i);
                    var remaining = Math.Max(0, deadline - Environment.TickCount64);
                    acquired = mutex.WaitOne((int)remaining);
                }
                catch (AbandonedMutexException)
                {
                    // The previous owner died while holding it; the OS hands us ownership.
                    acquired = true;
                }
                catch
                {
                    ReleaseLocked(i - 1);
                    throw;
                }

                if (!acquired)
                {
                    ReleaseLocked(i - 1);
                    throw new EcBusyException($"Timed out acquiring EC mutex '{Names[i]}'.");
                }
            }

            _ownerThreadId = current;
            _depth = 1;
        }
    }

    /// <summary>Releases one level of the lock.</summary>
    public void Release()
    {
        lock (_sync)
        {
            if (_depth == 0) return;

            if (Environment.CurrentManagedThreadId != _ownerThreadId)
                throw new InvalidOperationException("EC mutex released from a thread that does not own it.");

            if (--_depth > 0) return;

            ReleaseLocked(Names.Count - 1);
            _ownerThreadId = 0;
        }
    }

    private void ReleaseLocked(int fromIndex)
    {
        for (var i = fromIndex; i >= 0; i--)
        {
            var mutex = _mutexes[i];
            try
            {
                mutex.ReleaseMutex();
            }
            catch (ApplicationException)
            {
                // Not owned (abandoned-then-reacquired edge case); nothing to release.
            }
        }
    }

    private Mutex GetOrCreate(int index)
    {
        while (_mutexes.Count <= index) _mutexes.Add(null!);

        var existing = _mutexes[index];
        if (existing is not null) return existing;

        var mutex = MutexFor(Names[index]);
        _mutexes[index] = mutex;
        return mutex;
    }

    private static Mutex MutexFor(string name)
    {
        try
        {
            return new Mutex(initiallyOwned: false, name);
        }
        catch (UnauthorizedAccessException)
        {
            // Creating a Global\ object needs SeCreateGlobalPrivilege; fall back to the
            // session namespace so an unprivileged reader still cooperates with itself.
            if (name.StartsWith(@"Global\", StringComparison.OrdinalIgnoreCase))
                return new Mutex(initiallyOwned: false, name[@"Global\".Length..]);
            throw;
        }
        catch (IOException)
        {
            return new Mutex(initiallyOwned: false, name);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;

            foreach (var mutex in _mutexes)
                mutex?.Dispose();
            _mutexes.Clear();
        }
    }
}
