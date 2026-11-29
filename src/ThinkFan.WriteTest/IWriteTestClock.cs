using System.Diagnostics;

namespace ThinkFan.WriteTest;

/// <summary>Time source and sleeper, injectable so the test loop runs instantly under test.</summary>
public interface IWriteTestClock
{
    /// <summary>Monotonic time since the run started.</summary>
    TimeSpan Elapsed { get; }

    /// <summary>Wall clock, for the report's timestamps.</summary>
    DateTimeOffset UtcNow { get; }

    /// <summary>Waits, or (in a simulation) advances both clocks and the simulated machine.</summary>
    void Sleep(TimeSpan delay);
}

/// <summary>Real clock: <see cref="Stopwatch"/> for elapsed time, <see cref="DateTimeOffset.UtcNow"/> for absolute.</summary>
public sealed class SystemWriteTestClock : IWriteTestClock
{
    private readonly Stopwatch _stopwatch = Stopwatch.StartNew();

    /// <inheritdoc />
    public TimeSpan Elapsed => _stopwatch.Elapsed;

    /// <inheritdoc />
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;

    /// <inheritdoc />
    public void Sleep(TimeSpan delay)
    {
        if (delay > TimeSpan.Zero) Thread.Sleep(delay);
    }
}
