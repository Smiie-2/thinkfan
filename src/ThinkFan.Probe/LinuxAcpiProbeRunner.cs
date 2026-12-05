using System.Diagnostics;
using ThinkFan.Core.Ec;
using ThinkFan.Core.Hardware;

namespace ThinkFan.Probe;

/// <summary>
/// Linux <c>thinkpad_acpi</c> hardware probe and guarded write verifier producing the same
/// <see cref="EcProbeReport"/> and <see cref="WriteVerificationReport"/> schema as Windows.
/// </summary>
public sealed class LinuxAcpiProbeRunner
{
    private readonly ThinkPadAcpiOptions _baseOptions;
    private readonly int _sampleCount;
    private readonly TimeSpan _sampleInterval;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly Func<TimeSpan, Task> _delay;

    public LinuxAcpiProbeRunner(
        ThinkPadAcpiOptions? baseOptions = null,
        int sampleCount = 15,
        TimeSpan? sampleInterval = null,
        Func<DateTimeOffset>? utcNow = null,
        Func<TimeSpan, Task>? delay = null)
    {
        if (sampleCount < 1) throw new ArgumentOutOfRangeException(nameof(sampleCount));
        _baseOptions = baseOptions ?? new ThinkPadAcpiOptions();
        _sampleCount = sampleCount;
        _sampleInterval = sampleInterval ?? TimeSpan.FromMilliseconds(1500);
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        _delay = delay ?? Task.Delay;
    }

    public async Task<EcProbeReport> RunReadOnlyAsync(CancellationToken cancellationToken = default)
    {
        var started = _utcNow();
        var timer = Stopwatch.StartNew();
        var transportErrors = new List<string>();
        var reportErrors = new List<string>();
        var samples = new List<EcProbeSample>(_sampleCount);

        var fanProcExists = File.Exists(_baseOptions.FanProcPath);
        var fanControlEnabled = ThinkPadAcpiFan.IsFanControlEnabled(
            _baseOptions.ModuleFanControlParamPath,
            _baseOptions.FanProcPath);

        string? initialHex = null;
        string? worked = null;
        string? probeError = null;

        using var fan = new ThinkPadAcpiFan(new ThinkPadAcpiOptions
        {
            FanProcPath = _baseOptions.FanProcPath,
            ThermalProcPath = _baseOptions.ThermalProcPath,
            HwmonBasePath = _baseOptions.HwmonBasePath,
            ModuleFanControlParamPath = _baseOptions.ModuleFanControlParamPath,
            EnableWrites = false,
        });

        try
        {
            var initial = fan.ReadSnapshot();
            initialHex = $"0x{initial.Control.Raw:X2}";
            worked = fan.Name;
        }
        catch (Exception ex)
        {
            probeError = $"{ex.GetType().Name}: {ex.Message}";
            transportErrors.Add($"thinkpad_acpi: {probeError}");
        }

        var transportProbes = new[]
        {
            new TransportProbeResult(
                LayoutName: "LINUX_THINKPAD_ACPI",
                ModuleName: "thinkpad_acpi",
                ModuleFound: fanProcExists,
                ModuleSha256Matched: fanControlEnabled,
                Succeeded: worked is not null,
                InitialFanControlHex: initialHex,
                Error: probeError),
        };

        if (worked is null)
        {
            reportErrors.Add("thinkpad_acpi could not read fan/temperature telemetry.");
        }
        else
        {
            for (var index = 0; index < _sampleCount; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var sampleTimer = Stopwatch.StartNew();
                var errors = new List<string>();
                EcSnapshot? snap = null;
                try
                {
                    snap = fan.ReadSnapshot();
                }
                catch (Exception ex)
                {
                    errors.Add($"snapshot: {ex.GetType().Name}: {ex.Message}");
                }
                sampleTimer.Stop();

                var temps = new Dictionary<string, byte?>(EcSensors.All.Count);
                foreach (var sensor in EcSensors.All)
                {
                    var match = snap?.Temperatures.FirstOrDefault(t => t.Register == sensor.Register);
                    temps[$"0x{sensor.Register:X2}"] = match?.Celsius is { } c ? (byte)c : null;
                }

                byte? rpmLow = snap is { FanRpm: >= 0 } ? (byte)(snap.FanRpm & 0xFF) : null;
                byte? rpmHigh = snap is { FanRpm: >= 0 } ? (byte)((snap.FanRpm >> 8) & 0xFF) : null;

                samples.Add(new EcProbeSample(
                    index + 1,
                    _utcNow(),
                    sampleTimer.Elapsed.TotalMilliseconds,
                    rpmLow,
                    rpmHigh,
                    snap?.FanRpm,
                    temps,
                    snap?.Control.Raw,
                    FanSelect: null,
                    errors));

                if (index + 1 < _sampleCount && _sampleInterval > TimeSpan.Zero)
                {
                    await _delay(_sampleInterval).ConfigureAwait(false);
                }
            }
        }

        timer.Stop();
        var finished = _utcNow();
        return new EcProbeReport(
            started,
            finished,
            timer.Elapsed.TotalMilliseconds,
            worked,
            transportProbes,
            transportErrors,
            samples,
            EcProbeRunner.BuildSensorSummaries(samples),
            EcProbeRunner.BuildTimingSummary(samples),
            EcProbeRunner.BuildControlSummary(samples),
            reportErrors);
    }

    public async Task<WriteVerificationReport> RunWriteVerificationAsync(
        IReadOnlyList<string>? competingFanTools = null,
        TimeSpan? holdDuration = null,
        TimeSpan? pollInterval = null,
        TimeSpan? biosSettleDuration = null,
        CancellationToken cancellationToken = default)
    {
        var started = _utcNow();
        var hold = holdDuration ?? TimeSpan.FromSeconds(5);
        var poll = pollInterval ?? TimeSpan.FromSeconds(1);
        var settle = biosSettleDuration ?? TimeSpan.FromSeconds(4);

        var steps = new List<WriteStepResult>();
        var errors = new List<string>();
        string? abortedReason = null;
        int? baselineRpm = null;
        string? baselineControlHex = null;
        bool wroteControl = false;
        bool biosHandbackVerified = false;

        using var fan = new ThinkPadAcpiFan(new ThinkPadAcpiOptions
        {
            FanProcPath = _baseOptions.FanProcPath,
            ThermalProcPath = _baseOptions.ThermalProcPath,
            HwmonBasePath = _baseOptions.HwmonBasePath,
            ModuleFanControlParamPath = _baseOptions.ModuleFanControlParamPath,
            EnableWrites = true,
            AllowFullSpeedLevel = false,
            KernelWatchdogSeconds = 15,
            WriteProcCommand = _baseOptions.WriteProcCommand,
        });

        try
        {
            if (competingFanTools is { Count: > 0 })
            {
                abortedReason = $"Competing fan tool running: {string.Join(", ", competingFanTools)}.";
                return BuildReport();
            }

            if (!ThinkPadAcpiFan.IsFanControlEnabled(_baseOptions.ModuleFanControlParamPath, _baseOptions.FanProcPath))
            {
                abortedReason = "thinkpad_acpi fan_control=1 is not enabled; refusing write test.";
                return BuildReport();
            }

            var initial = fan.ReadSnapshot();
            baselineControlHex = $"0x{initial.Control.Raw:X2}";
            baselineRpm = initial.FanRpm >= 0 ? initial.FanRpm : null;

            if (!initial.BiosOwnsFan)
            {
                abortedReason = $"Initial fan level is {initial.Control} (expected auto/0x80); refusing write test.";
                return BuildReport();
            }

            if (initial.MaxTemperature is null)
            {
                abortedReason = "No valid temperature sensor reading; refusing write test.";
                return BuildReport();
            }

            if (initial.MaxTemperature >= EcWriteVerifier.MaxSafeStartTempC)
            {
                abortedReason = $"Initial max temperature is {initial.MaxTemperature} °C (>= {EcWriteVerifier.MaxSafeStartTempC} °C limit); cool down before testing.";
                return BuildReport();
            }

            wroteControl = true;
            var lv2 = await HoldLevelAsync(fan, "Level 2", FanLevel.Level2, hold, poll, cancellationToken).ConfigureAwait(false);
            steps.Add(lv2);

            if (!lv2.AbortedForSafety && lv2.Error is null)
            {
                var lv5 = await HoldLevelAsync(fan, "Level 5", FanLevel.Level5, hold, poll, cancellationToken).ConfigureAwait(false);
                steps.Add(lv5);
                if (lv5.AbortedForSafety)
                {
                    abortedReason = $"Temperature reached >= {EcWriteVerifier.AbortTempC} °C during Level 5; aborted to BIOS auto.";
                }
            }
            else if (lv2.AbortedForSafety)
            {
                abortedReason = $"Temperature reached >= {EcWriteVerifier.AbortTempC} °C during Level 2; aborted to BIOS auto.";
            }

            biosHandbackVerified = fan.HandToBios();
            if (settle > TimeSpan.Zero)
            {
                await _delay(settle).ConfigureAwait(false);
            }

            var finalSnap = fan.ReadSnapshot();
            steps.Add(new WriteStepResult(
                TargetLabel: "BIOS Auto (0x80)",
                TargetControlByte: EcRegisters.FanControlBiosBit,
                ReadBackHex: $"0x{finalSnap.Control.Raw:X2}",
                MinRpm: null,
                MaxRpm: null,
                FinalRpm: finalSnap.FanRpm >= 0 ? finalSnap.FanRpm : null,
                MaxTempC: finalSnap.MaxTemperature,
                ExternalOverwriteDetected: !biosHandbackVerified,
                AbortedForSafety: false,
                Error: biosHandbackVerified ? null : "thinkpad_acpi did not read back auto (0x80) after hand-back."));
        }
        catch (Exception ex)
        {
            errors.Add($"{ex.GetType().Name}: {ex.Message}");
            abortedReason ??= $"{ex.GetType().Name}: {ex.Message}";
        }
        finally
        {
            if (wroteControl && !biosHandbackVerified)
            {
                try { biosHandbackVerified = fan.HandToBios(); }
                catch (Exception ex) { errors.Add($"HandToBios: {ex.Message}"); }
            }
        }

        return BuildReport();

        WriteVerificationReport BuildReport()
        {
            var lv2Max = steps.FirstOrDefault(s => s.TargetControlByte == 2)?.MaxRpm;
            var lv5Max = steps.FirstOrDefault(s => s.TargetControlByte == 5)?.MaxRpm;
            var rpmResponded = (lv2Max is > 0 || lv5Max is > 0) &&
                               (baselineRpm is null || lv5Max != baselineRpm || lv2Max != baselineRpm);

            return new WriteVerificationReport(
                StartedUtc: started,
                FinishedUtc: _utcNow(),
                AbortedReason: abortedReason,
                BaselineRpm: baselineRpm,
                BaselineControlHex: baselineControlHex,
                Steps: steps,
                DualFanCheck: null,
                BiosHandbackVerified: biosHandbackVerified,
                RpmResponded: rpmResponded,
                Errors: errors);
        }
    }

    private async Task<WriteStepResult> HoldLevelAsync(
        ThinkPadAcpiFan fan,
        string label,
        FanLevel target,
        TimeSpan holdDuration,
        TimeSpan pollInterval,
        CancellationToken cancellationToken)
    {
        try
        {
            fan.SetControl(target);
            var elapsed = TimeSpan.Zero;
            int? minRpm = null, maxRpm = null, finalRpm = null, maxTemp = null;
            byte? lastReadBack = null;
            bool externalOverwrite = false;

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var snap = fan.ReadSnapshot();
                lastReadBack = snap.Control.Raw;
                if (snap.Control != target)
                {
                    externalOverwrite = true;
                }

                if (snap.FanRpm >= 0)
                {
                    finalRpm = snap.FanRpm;
                    minRpm = minRpm is null ? snap.FanRpm : Math.Min(minRpm.Value, snap.FanRpm);
                    maxRpm = maxRpm is null ? snap.FanRpm : Math.Max(maxRpm.Value, snap.FanRpm);
                }

                if (snap.MaxTemperature is { } temp)
                {
                    maxTemp = maxTemp is null ? temp : Math.Max(maxTemp.Value, temp);
                    if (temp >= EcWriteVerifier.AbortTempC)
                    {
                        return new WriteStepResult(label, target.Raw, $"0x{lastReadBack.Value:X2}",
                            minRpm, maxRpm, finalRpm, maxTemp, externalOverwrite, AbortedForSafety: true, Error: null);
                    }
                }

                if (elapsed >= holdDuration) break;

                var step = pollInterval > TimeSpan.Zero ? pollInterval : holdDuration;
                await _delay(step).ConfigureAwait(false);
                elapsed += step;
            }

            return new WriteStepResult(
                label,
                target.Raw,
                lastReadBack.HasValue ? $"0x{lastReadBack.Value:X2}" : null,
                minRpm,
                maxRpm,
                finalRpm,
                maxTemp,
                externalOverwrite,
                AbortedForSafety: false,
                Error: null);
        }
        catch (Exception ex)
        {
            return new WriteStepResult(label, target.Raw, null, null, null, null, null, false, false,
                $"{ex.GetType().Name}: {ex.Message}");
        }
    }
}
