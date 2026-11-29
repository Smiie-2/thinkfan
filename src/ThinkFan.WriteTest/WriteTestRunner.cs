using System.Globalization;
using ThinkFan.Core.Ec;
using ThinkFan.Core.Hardware;

namespace ThinkFan.WriteTest;

/// <summary>Asks the operator to confirm the run. Program prompts on the console; tests inject a stub.</summary>
public interface IConfirmationPrompt
{
    /// <summary>Returns true only when the operator typed YES.</summary>
    bool Confirm(string message);
}

/// <summary>Reads machine identity for the report; injectable so tests need no WMI.</summary>
public interface IMachineInfoSource
{
    /// <summary>Model and BIOS version.</summary>
    MachineInfo Read();
}

/// <summary>
/// The one-shot, guarded write test: two known levels, a BIOS hand-back, and enough sampling to
/// say whether the fan obeyed.
/// </summary>
/// <remarks>
/// <para>Nothing here is hardware-specific: transport, clock, elevation check, process list,
/// confirmation and the WMI reader are all injected, so every rule below is exercised in the test
/// suite against <c>FakeEcTransport</c>/<c>SimulatedEc</c> — never against a real EC.</para>
/// <para>Write surface: register 0x2F only, and only 0x02, 0x05 or 0x80 (enforced by
/// <see cref="FanWriteGuard"/>). Register 0x31 is touched only by <see cref="ThinkPadFan"/> with
/// the fan-selector values.</para>
/// <para>The 0x80 hand-back runs from this method's <c>finally</c> through
/// <see cref="HandBackController.Ensure"/>, which Program also wires to Ctrl+C and process exit.</para>
/// </remarks>
public sealed class WriteTestRunner
{
    private static readonly byte[] MainTemperatureRegisters =
        Enumerable.Range(EcRegisters.Temp0, EcRegisters.MainSensorCount).Select(x => (byte)x).ToArray();

    /// <summary>Registers the preflight temperature gate looks at (0x78..0x7C, per the SPEC).</summary>
    private static readonly byte[] PreflightTemperatureRegisters = { 0x78, 0x79, 0x7A, 0x7B, 0x7C };

    private readonly IReadOnlyList<WriteTestTransportCandidate> _candidates;
    private readonly WriteTestOptions _options;
    private readonly IWriteTestClock _clock;
    private readonly IElevationCheck _elevation;
    private readonly IProcessLister _processes;
    private readonly IMachineInfoSource _machine;
    private readonly IConfirmationPrompt _confirmation;
    private readonly Action<string> _log;

    /// <summary>Creates a runner. Every side effect arrives through a constructor parameter.</summary>
    public WriteTestRunner(
        IReadOnlyList<WriteTestTransportCandidate> candidates,
        WriteTestOptions options,
        IWriteTestClock clock,
        IElevationCheck elevation,
        IProcessLister processes,
        IMachineInfoSource machine,
        IConfirmationPrompt confirmation,
        Action<string>? log = null)
    {
        if (candidates is null || candidates.Count == 0)
            throw new ArgumentException("At least one transport candidate is required.", nameof(candidates));

        _candidates = candidates;
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _elevation = elevation ?? throw new ArgumentNullException(nameof(elevation));
        _processes = processes ?? throw new ArgumentNullException(nameof(processes));
        _machine = machine ?? throw new ArgumentNullException(nameof(machine));
        _confirmation = confirmation ?? throw new ArgumentNullException(nameof(confirmation));
        _log = log ?? (_ => { });
    }

    /// <summary>
    /// Verified 0x80 hand-back. Non-null once the transport is open, so the program can wire
    /// Ctrl+C / process-exit handlers to <see cref="HandBackController.Ensure"/>.
    /// </summary>
    public HandBackController? HandBack { get; private set; }

    /// <summary>The fan model, once the transport opened (diagnostics).</summary>
    public ThinkPadFan? Fan { get; private set; }

    /// <summary>
    /// Runs preflight, confirmation and the three steps, and always leaves the fan in BIOS mode.
    /// </summary>
    public WriteTestReport Run()
    {
        var state = new RunState(_clock.UtcNow, _machine.Read(), _options.FanOptions.SingleFan);

        try
        {
            Execute(state);
        }
        catch (Exception ex)
        {
            // A bug must not leave the fan at a level: record it and let the finally block fix
            // the fan, exactly like a safety abort.
            state.Abort($"unexpected error: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            // The one write that must never be skipped: whatever happened above, hand the fan
            // back to the EC's own curve and report whether the EC confirmed it. HandBack is armed
            // only once preflight passed and the operator confirmed, so a refused run writes nothing.
            var confirmed = HandBack?.Ensure() ?? false;
            state.HandBackConfirmed = confirmed;
            if (HandBack is not null && !confirmed)
                state.SafetyEvents.Add("the final 0x80 hand-back was not confirmed by the EC");
        }

        return state.Build(_clock.UtcNow);
    }

    private void Execute(RunState state)
    {
        // ---- preflight: elevation and competing processes --------------------------------
        PreflightEnvironment(state);

        // ---- preflight: transport -------------------------------------------------------
        EcSnapshot? initial = null;
        if (state.PreflightFailures.Count == 0)
            initial = PreflightTransport(state);

        if (initial is not null)
        {
            state.Initial = initial;
            state.StartState = BuildStartState(initial, state.StartedUtc);
        }

        // ---- preflight: temperature gate -------------------------------------------------
        if (initial is not null)
        {
            var hottest = HottestPreflightTemperature(initial);
            if (hottest is { } celsius && celsius >= _options.PreflightMaximumTemperatureC)
                state.Refuse(
                    $"The machine is too hot to test: the hottest sensor (0x78-0x7C) reads {celsius} °C and the " +
                    $"test only starts below {_options.PreflightMaximumTemperatureC:0} °C. Let it cool and run again.");
        }

        if (state.PreflightFailures.Count > 0 || initial is null)
        {
            state.Log.Add("Preflight refused to run; nothing was written to the EC.");
            state.Log.AddRange(state.PreflightFailures);
            return;
        }

        // ---- confirmation ---------------------------------------------------------------
        var prompt =
            $"Fan write test on {state.Machine.Model ?? "this machine"}:\n" +
            $"  transport  : {state.TransportName}\n" +
            $"  start      : 0x2F = 0x{initial.Control.Raw:X2}, {DescribeRpm(initial.FanRpm)}, " +
            $"hottest sensor {HottestPreflightTemperature(initial)?.ToString(CultureInfo.InvariantCulture) ?? "n/a"} °C\n" +
            $"  level 2    : {_options.LevelSeconds} s\n" +
            $"  level 5    : {_options.LevelSeconds} s\n" +
            $"  hand-back  : 0x80 (BIOS auto) for {_options.HandBackSeconds} s, then verified again\n" +
            $"  abort when : any sensor >= {_options.AbortTemperatureC:0} °C, " +
            $"{_options.MaxConsecutiveReadFailures} failed reads in a row, or a write throws\n";

        if (!_options.AssumeYes && !_confirmation.Confirm(prompt))
        {
            // Nothing was written, so there is nothing to hand back: arm the controller only now.
            state.Abort("operator declined the confirmation");
            state.Log.Add("Not confirmed; nothing was written to the EC.");
            return;
        }

        // From here on the test may write, so the guaranteed hand-back is armed.
        HandBack = new HandBackController(Fan!, _options.FanOptions.Sleep, _options.HandBackAttempts);

        _log($"Starting: {state.TransportName}, start 0x2F = 0x{initial.Control.Raw:X2}, {DescribeRpm(initial.FanRpm)}");

        // ---- the two level steps --------------------------------------------------------
        int? previousTail = initial.FanRpm < 0 ? null : initial.FanRpm;
        var abort = RunLevelStep(state, FanLevel.Level2, RpmDirection.Up, previousTail, out previousTail);
        if (abort is null)
            abort = RunLevelStep(state, FanLevel.Level5, RpmDirection.Up, previousTail, out _);

        // ---- hand-back step -------------------------------------------------------------
        if (abort is null)
            abort = RunHandBackStep(state);

        if (abort is not null) state.Abort(abort);
    }

    private void PreflightEnvironment(RunState state)
    {
        if (!_elevation.IsElevated())
            state.Refuse(
                "This test must run elevated (as Administrator): the EC is only writable through PawnIO " +
                "from an elevated process.");

        var competitors = _processes.FindByPrefix("TPFanControl");
        if (competitors.Count > 0)
        {
            var names = string.Join(", ", competitors.Distinct(StringComparer.OrdinalIgnoreCase));
            state.Refuse(
                $"{names} is running. TPFanControl writes 0x2F as well and the two would fight over the EC. " +
                "Close it and run again.");
        }
    }

    private EcSnapshot? PreflightTransport(RunState state)
    {
        foreach (var candidate in _candidates)
        {
            IEcTransport? inner = null;
            try
            {
                inner = candidate.Create();
                var guarded = new FanWriteGuard(inner);
                var fan = new ThinkPadFan(guarded, _options.FanOptions);
                guarded.Open();

                // A complete snapshot proves the registers this test depends on actually read.
                var snapshot = fan.ReadSnapshot();

                Fan = fan;
                state.TransportName = string.IsNullOrWhiteSpace(inner.Name) ? candidate.Name : inner.Name;
                return snapshot;
            }
            catch (Exception ex)
            {
                state.TransportErrors.Add($"{candidate.Name}: {ex.GetType().Name}: {ex.Message}");
                inner?.Dispose();
            }
        }

        state.Refuse(
            "Could not open the EC transport. Check that PawnIO is installed and running, that LpcACPIEC.bin, " +
            "LpcThinkpadEC.bin and PawnIOLib.dll sit next to the exe, and that this really is a ThinkPad.");
        return null;
    }

    /// <summary>Writes one level, samples it, and records the step and its verdict.</summary>
    /// <returns>An abort reason, or null.</returns>
    private string? RunLevelStep(
        RunState state,
        FanLevel level,
        RpmDirection direction,
        int? previousTail,
        out int? tail)
    {
        var name = level.ToString();
        var samples = new List<WriteTestSample>();
        var errors = new List<string>();
        tail = null;

        _log($"Step {name}: writing 0x{level.Raw:X2} for {_options.LevelSeconds} s");

        bool writeOk;
        string? writeError = null;

        try
        {
            writeOk = Fan!.TrySetControl(level);
        }
        catch (Exception ex)
        {
            // Any write exception is a safety abort: the EC state is unknown, so the finally block
            // hands the fan back.
            writeError = $"{ex.GetType().Name}: {ex.Message}";
            state.SafetyEvents.Add($"write to 0x2F failed ({writeError}); aborting");
            state.Steps.Add(UnsampledStep(name, "level", level, _options.LevelSeconds, writeError, direction,
                "aborted: the write threw"));
            return $"EC write failed: {writeError}";
        }

        var readBack = TryReadControl(out var readBackError);
        if (readBackError is not null) errors.Add($"read-back: {readBackError}");

        var readBackMatched = writeOk && readBack == level.Raw;
        if (!writeOk) state.SafetyEvents.Add($"{name}: the EC never confirmed the requested level.");

        var abort = SampleStep(state, samples, errors, name, _options.LevelSeconds, level);

        tail = StepVerdictLogic.AverageTailRpm(samples, _options.DirectionSampleCount);
        var verdict = StepVerdictLogic.Evaluate(readBackMatched, direction, previousTail, tail, _options.MinimumRpmDelta);

        state.Steps.Add(BuildStep(name, "level", level, _options.LevelSeconds, writeOk, writeError, readBack,
            readBackMatched, tail, direction, verdict, samples, errors));

        return abort;
    }

    /// <summary>Writes 0x80, samples the BIOS curve, and records the step. No direction is judged.</summary>
    /// <returns>An abort reason, or null.</returns>
    private string? RunHandBackStep(RunState state)
    {
        var samples = new List<WriteTestSample>();
        var errors = new List<string>();
        const string Name = "BIOS hand-back";

        _log($"Step {Name}: writing 0x80 for {_options.HandBackSeconds} s");

        // Use the same latched, retried controller the finally block and the process-exit handlers
        // use, so this step *is* the guaranteed hand-back and the finally becomes a no-op.
        var writeOk = HandBack!.Ensure();

        if (!writeOk)
            state.SafetyEvents.Add("the hand-back step could not confirm 0x80; the finally block will not retry it");

        var readBack = TryReadControl(out var readBackError);
        if (readBackError is not null) errors.Add($"read-back: {readBackError}");

        var readBackMatched = writeOk && readBack == FanLevel.BiosAuto.Raw;

        var abort = SampleStep(state, samples, errors, Name, _options.HandBackSeconds, FanLevel.BiosAuto);
        var tail = StepVerdictLogic.AverageTailRpm(samples, _options.DirectionSampleCount);
        var verdict = StepVerdictLogic.Evaluate(readBackMatched, RpmDirection.None, null, tail, _options.MinimumRpmDelta);

        state.Steps.Add(BuildStep(Name, "hand-back", FanLevel.BiosAuto, _options.HandBackSeconds, writeOk,
            writeOk ? null : "the EC did not confirm 0x80 after every retry", readBack, readBackMatched, tail,
            RpmDirection.None, verdict, samples, errors));

        return abort;
    }

    /// <summary>
    /// Samples RPM + temperatures once per interval for the step's duration.
    /// </summary>
    /// <returns>An abort reason when a safety limit trips, else null.</returns>
    private string? SampleStep(
        RunState state,
        List<WriteTestSample> samples,
        List<string> errors,
        string stepName,
        int durationSeconds,
        FanLevel level)
    {
        var consecutiveFailures = 0;
        var seconds = Math.Max(1, durationSeconds);

        for (var i = 0; i < seconds; i++)
        {
            var sample = ReadSample(i + 1, level);
            samples.Add(sample);

            if (sample.Errors.Count > 0)
            {
                consecutiveFailures++;
                errors.AddRange(sample.Errors.Select(e => $"sample {sample.Index}: {e}"));

                if (consecutiveFailures >= _options.MaxConsecutiveReadFailures)
                {
                    var reason = $"{consecutiveFailures} consecutive EC read failures in step '{stepName}'";
                    state.SafetyEvents.Add(reason + "; handing the fan back to the BIOS");
                    return reason;
                }
            }
            else
            {
                consecutiveFailures = 0;
            }

            var hottest = HottestSampleTemperature(sample);
            if (hottest >= _options.AbortTemperatureC)
            {
                var reason = $"temperature {hottest} °C reached the {_options.AbortTemperatureC:0} °C limit in step '{stepName}'";
                state.SafetyEvents.Add(reason + "; handing the fan back to the BIOS");
                return reason;
            }

            if (i + 1 < seconds) _clock.Sleep(_options.SampleInterval);
        }

        return null;
    }

    private WriteTestSample ReadSample(int index, FanLevel level)
    {
        var temperatures = new Dictionary<string, int?>(StringComparer.Ordinal);
        foreach (var register in MainTemperatureRegisters) temperatures[$"0x{register:X2}"] = null;

        int? rpm = null;
        byte? control = null;
        var sampleErrors = new List<string>();

        try
        {
            // One coherent read: control byte, RPM word and every sensor. ThinkPadFan never
            // returns a partial snapshot, so a failure here is a failed sample.
            var snapshot = Fan!.ReadSnapshot();
            control = snapshot.Control.Raw;
            if (snapshot.FanRpm >= 0) rpm = snapshot.FanRpm;

            foreach (var register in MainTemperatureRegisters)
            {
                var reading = snapshot.Temperatures.FirstOrDefault(t => t.Register == register);
                temperatures[$"0x{register:X2}"] = reading.Celsius;
            }
        }
        catch (Exception ex)
        {
            sampleErrors.Add($"{ex.GetType().Name}: {ex.Message}");
        }

        return new WriteTestSample(
            index,
            _clock.Elapsed.TotalSeconds,
            _clock.UtcNow,
            level.ToString(),
            control is { } c ? $"0x{c:X2}" : null,
            rpm,
            temperatures,
            sampleErrors);
    }

    private byte? TryReadControl(out string? error)
    {
        try
        {
            error = null;
            return Fan?.ReadControl().Raw;
        }
        catch (Exception ex)
        {
            error = $"{ex.GetType().Name}: {ex.Message}";
            return null;
        }
    }

    private static int? HottestSampleTemperature(WriteTestSample sample)
    {
        int? hottest = null;
        foreach (var value in sample.TemperaturesC.Values)
        {
            if (value is not { } celsius) continue;
            if (hottest is null || celsius > hottest) hottest = celsius;
        }

        return hottest;
    }

    private static WriteTestStepReport BuildStartState(EcSnapshot initial, DateTimeOffset startedUtc)
    {
        var temperatures = new Dictionary<string, int?>(StringComparer.Ordinal);
        foreach (var register in MainTemperatureRegisters)
        {
            var reading = initial.Temperatures.FirstOrDefault(t => t.Register == register);
            temperatures[$"0x{register:X2}"] = reading.Celsius;
        }

        var sample = new WriteTestSample(
            1, 0, startedUtc, null, $"0x{initial.Control.Raw:X2}",
            initial.FanRpm < 0 ? null : initial.FanRpm, temperatures, Array.Empty<string>());

        var hottest = HottestSampleTemperature(sample);

        return new WriteTestStepReport(
            Name: "start state",
            Kind: "start",
            RequestedLevel: null,
            RequestedLevelHex: null,
            DurationSeconds: 0,
            WriteOk: null,
            WriteError: null,
            ReadBackControl: initial.Control.Raw,
            ReadBackMatched: true,
            RpmMin: sample.Rpm,
            RpmMax: sample.Rpm,
            TailRpmAverage: sample.Rpm,
            MaxTemperatureC: hottest,
            StartTemperatureC: hottest,
            EndTemperatureC: hottest,
            ExpectedDirection: "None",
            Follows: null,
            VerdictReason: "baseline; no level was requested",
            Samples: new[] { sample },
            Errors: Array.Empty<string>());
    }

    private static WriteTestStepReport BuildStep(
        string name,
        string kind,
        FanLevel level,
        int durationSeconds,
        bool writeOk,
        string? writeError,
        byte? readBack,
        bool readBackMatched,
        int? tail,
        RpmDirection direction,
        StepVerdict verdict,
        List<WriteTestSample> samples,
        List<string> errors)
    {
        var rpms = samples.Where(s => s.Rpm is not null).Select(s => s.Rpm!.Value).ToList();
        var temps = samples
            .SelectMany(s => s.TemperaturesC.Values)
            .Where(v => v is not null)
            .Select(v => v!.Value)
            .ToList();

        return new WriteTestStepReport(
            Name: name,
            Kind: kind,
            RequestedLevel: level.ToString(),
            RequestedLevelHex: $"0x{level.Raw:X2}",
            DurationSeconds: durationSeconds,
            WriteOk: writeOk,
            WriteError: writeError,
            ReadBackControl: readBack,
            ReadBackMatched: readBackMatched,
            RpmMin: rpms.Count == 0 ? null : rpms.Min(),
            RpmMax: rpms.Count == 0 ? null : rpms.Max(),
            TailRpmAverage: tail,
            MaxTemperatureC: temps.Count == 0 ? null : temps.Max(),
            StartTemperatureC: temps.Count == 0 ? null : temps[0],
            EndTemperatureC: temps.Count == 0 ? null : temps[^1],
            ExpectedDirection: RpmDirectionName(direction),
            Follows: verdict.Follows,
            VerdictReason: verdict.Reason,
            Samples: samples,
            Errors: errors);
    }

    private static WriteTestStepReport UnsampledStep(
        string name,
        string kind,
        FanLevel level,
        int durationSeconds,
        string writeError,
        RpmDirection direction,
        string reason) =>
        new(name, kind, level.ToString(), $"0x{level.Raw:X2}", durationSeconds, false, writeError, null, false,
            null, null, null, null, null, null, RpmDirectionName(direction), false, reason,
            Array.Empty<WriteTestSample>(), Array.Empty<string>());

    private static string RpmDirectionName(RpmDirection direction) => direction switch
    {
        RpmDirection.Up => "Up",
        RpmDirection.Down => "Down",
        _ => "None",
    };

    private static string DescribeRpm(int rpm) => rpm < 0 ? "no reading" : $"{rpm} rpm";

    /// <summary>
    /// Preflight gate: the hottest of 0x78..0x7C, ignoring absent/invalid values (the SPEC's
    /// "values in 1..119, ignore null").
    /// </summary>
    private static int? HottestPreflightTemperature(EcSnapshot snapshot)
    {
        int? hottest = null;

        foreach (var reading in snapshot.Temperatures)
        {
            if (!PreflightTemperatureRegisters.Contains(reading.Register)) continue;
            if (reading.Celsius is not { } celsius || celsius is < 1 or > 119) continue;
            if (hottest is null || celsius > hottest) hottest = celsius;
        }

        return hottest;
    }

    /// <summary>Mutable state of one run, so the finally block can still finish the report.</summary>
    private sealed class RunState
    {
        public RunState(DateTimeOffset startedUtc, MachineInfo machine, bool singleFan)
        {
            StartedUtc = startedUtc;
            Machine = machine;
            SingleFan = singleFan;
        }

        public DateTimeOffset StartedUtc { get; }
        public MachineInfo Machine { get; }
        public bool SingleFan { get; }
        public string? TransportName { get; set; }
        public EcSnapshot? Initial { get; set; }
        public WriteTestStepReport? StartState { get; set; }
        public List<WriteTestStepReport> Steps { get; } = new();
        public List<string> PreflightFailures { get; } = new();
        public List<string> TransportErrors { get; } = new();
        public List<string> SafetyEvents { get; } = new();
        public List<string> Log { get; } = new();
        public string? AbortReason { get; private set; }
        public bool HandBackConfirmed { get; set; }

        public void Refuse(string reason) => PreflightFailures.Add(reason);

        public void Abort(string reason) => AbortReason ??= reason;

        public WriteTestReport Build(DateTimeOffset finishedUtc)
        {
            var levelSteps = Steps.Where(s => s.Kind == "level").ToList();
            var allLevelStepsConfirmed = PreflightFailures.Count == 0
                && levelSteps.Count == 2
                && levelSteps.All(s => s.ReadBackMatched);
            var anyFollowed = Steps.Any(s => s.Follows == true);

            var verdict = PreflightFailures.Count > 0
                ? $"aborted: preflight failed ({PreflightFailures.Count} problem{(PreflightFailures.Count == 1 ? "" : "s")})"
                : StepVerdictLogic.OverallVerdict(AbortReason, HandBackConfirmed, anyFollowed, allLevelStepsConfirmed);

            var summary = new List<string>(Log);

            if (PreflightFailures.Count == 0 && StartState is not null)
            {
                summary.Add($"Started with 0x2F = 0x{StartState.ReadBackControl:X2}, " +
                            $"{DescribeRpm(StartState.TailRpmAverage ?? -1)}.");
                summary.AddRange(SummariseSteps(Steps));
                summary.Add(HandBackConfirmed
                    ? "Final 0x80 hand-back: confirmed by the EC (the BIOS owns the fan again)."
                    : "Final 0x80 hand-back: NOT confirmed; 0x80 is the firmware's power-on default, so the fan is still BIOS-controlled once this process exits.");
            }

            summary.Add($"Transport: {TransportName ?? "none"}.");
            summary.Add($"Overall: {verdict}.");

            return new WriteTestReport
            {
                StartedUtc = StartedUtc,
                FinishedUtc = finishedUtc,
                DurationSeconds = Math.Max(0, (finishedUtc - StartedUtc).TotalSeconds),
                Machine = Machine,
                Transport = TransportName,
                TransportErrors = TransportErrors,
                SingleFan = SingleFan,
                PreflightPassed = PreflightFailures.Count == 0 && TransportName is not null,
                PreflightFailures = PreflightFailures,
                StartControl = Initial?.Control.Raw,
                StartControlText = Initial?.Control.ToString(),
                StartRpm = Initial is { } i && i.FanRpm >= 0 ? i.FanRpm : null,
                StartState = StartState,
                Steps = Steps,
                AbortReason = AbortReason,
                SafetyEvents = SafetyEvents,
                HandBackConfirmed = HandBackConfirmed,
                OverallVerdict = verdict,
                Summary = summary,
            };
        }

        private static IEnumerable<string> SummariseSteps(IEnumerable<WriteTestStepReport> steps)
        {
            foreach (var step in steps)
            {
                var rpm = step.RpmMin is null ? "rpm unreadable" : $"rpm {step.RpmMin}-{step.RpmMax}";
                var readBack = step.ReadBackControl is { } c ? $"0x{c:X2}" : "unreadable";
                var follows = step.Follows switch
                {
                    true => "followed",
                    false => "did NOT follow",
                    null => "not judged",
                };

                yield return $"{step.Name}: wrote {step.RequestedLevelHex ?? "-"}, read back {readBack} " +
                             $"({(step.ReadBackMatched ? "match" : "MISMATCH")}), {rpm}, " +
                             $"max {step.MaxTemperatureC?.ToString(CultureInfo.InvariantCulture) ?? "n/a"} °C " +
                             $"-> {follows}: {step.VerdictReason}";
            }
        }
    }
}
