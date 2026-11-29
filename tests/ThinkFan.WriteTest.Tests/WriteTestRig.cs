using ThinkFan.Core.Ec;
using ThinkFan.Core.Hardware;
using ThinkFan.Core.Simulation;
using ThinkFan.WriteTest;

namespace ThinkFan.WriteTest.Tests;

/// <summary>
/// Builds a write-test rig on the simulated EC. Nothing here constructs PawnIoPortIo, opens a port
/// or touches a real register: the transport is <see cref="FakeEcTransport"/> over
/// <see cref="SimulatedEc"/>, exactly like the Core tests.
/// </summary>
public sealed class WriteTestRig
{
    public WriteTestRig(
        SimulatedEcOptions? ecuOptions = null,
        Func<WriteTestOptions, WriteTestOptions>? configure = null,
        bool elevated = true,
        string[]? competingProcesses = null,
        bool confirm = true)
    {
        // No DTT steal: the write test must see a clean response; the watchdog/re-assert paths
        // belong to SafetyController, not here.
        Ecu = new SimulatedEc(ecuOptions ?? new SimulatedEcOptions
        {
            DttOverrideInterval = null,
            IdleTemperatureC = 40,
            AmbientTemperatureC = 25,
        });

        Transport = new FakeEcTransport(Ecu, new EcTransportOptions { UseEcMutex = false });

        Clock = new FakeWriteTestClock(Ecu);

        var options = new WriteTestOptions
        {
            // Simulated seconds instead of real ones; the fake clock advances the plant.
            LevelSeconds = 20,
            HandBackSeconds = 15,
            SampleInterval = TimeSpan.FromSeconds(1),
            AssumeYes = true,
        };

        if (configure is not null) options = configure(options);
        Options = options;

        Confirmation = new StubConfirmation(confirm);
        Machine = new StubMachineInfo();

        Runner = new WriteTestRunner(
            new[] { new WriteTestTransportCandidate("simulated", () => Transport) },
            options,
            Clock,
            new StubElevation(elevated),
            new StubProcessLister(competingProcesses ?? Array.Empty<string>()),
            Machine,
            Confirmation);
    }

    public SimulatedEc Ecu { get; }
    public FakeEcTransport Transport { get; }
    public FakeWriteTestClock Clock { get; }
    public WriteTestOptions Options { get; }
    public StubConfirmation Confirmation { get; }
    public StubMachineInfo Machine { get; }
    public WriteTestRunner Runner { get; }

    /// <summary>Runs the test and returns the report.</summary>
    public WriteTestReport Run() => Runner.Run();

    /// <summary>Registers written to 0x2F, in order, as values.</summary>
    public IReadOnlyList<byte> FanControlWrites => Transport.WriteLog
        .Where(w => w.Register == EcRegisters.FanControl)
        .Select(w => w.Value)
        .ToList();

    /// <summary>Every distinct register the run wrote (the write-surface assertion).</summary>
    public IReadOnlySet<byte> WrittenRegisters => Transport.WriteLog.Select(w => w.Register).ToHashSet();
}

/// <summary>
/// Clock that advances the simulated plant instead of sleeping, so a 60 "second" test runs in
/// microseconds. Elapsed and wall time both move by exactly the requested delay.
/// </summary>
public sealed class FakeWriteTestClock : IWriteTestClock
{
    private readonly SimulatedEc _ecu;
    private TimeSpan _elapsed = TimeSpan.Zero;
    private DateTimeOffset _now = new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);

    public FakeWriteTestClock(SimulatedEc ecu) => _ecu = ecu;

    public TimeSpan Elapsed => _elapsed;

    public DateTimeOffset UtcNow => _now;

    /// <summary>Total simulated time spent "sleeping".</summary>
    public TimeSpan Slept => _elapsed;

    /// <summary>Optional hook run after each simulated delay (used to heat the simulated machine).</summary>
    public Action? OnSleep { get; set; }

    public void Sleep(TimeSpan delay)
    {
        if (delay <= TimeSpan.Zero) return;

        _elapsed += delay;
        _now += delay;
        _ecu.Advance(delay);
        OnSleep?.Invoke();
    }
}

/// <summary>Elevation stub: the suite must pass in a normal shell.</summary>
public sealed class StubElevation : IElevationCheck
{
    private readonly bool _elevated;
    public StubElevation(bool elevated) => _elevated = elevated;
    public bool IsElevated() => _elevated;
}

/// <summary>Process-list stub: preflight must be testable without TPFanControl installed.</summary>
public sealed class StubProcessLister : IProcessLister
{
    private readonly string[] _names;
    public StubProcessLister(string[] names) => _names = names;

    public IReadOnlyList<string> FindByPrefix(string namePrefix) =>
        _names.Where(n => n.StartsWith(namePrefix, StringComparison.OrdinalIgnoreCase)).ToList();
}

/// <summary>WMI stub: no real machine query in tests.</summary>
public sealed class StubMachineInfo : IMachineInfoSource
{
    public MachineInfo Read() => new("21M7 (simulated)", "R2JET48W (simulated)", Array.Empty<string>());
}

/// <summary>Confirmation stub that answers a fixed value and records the prompt.</summary>
public sealed class StubConfirmation : IConfirmationPrompt
{
    private readonly bool _answer;

    public StubConfirmation(bool answer) => _answer = answer;

    public string? LastPrompt { get; private set; }

    public int CallCount { get; private set; }

    public bool Confirm(string message)
    {
        LastPrompt = message;
        CallCount++;
        return _answer;
    }
}
