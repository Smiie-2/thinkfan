using ThinkFan.Core.Ec;
using ThinkFan.Core.Hardware;

namespace ThinkFan.Probe;

/// <summary>
/// Guarded write-verification test for new ThinkPad models:
/// checks preflight safety, tests Level 2 and Level 5 with read-back & RPM polling,
/// optionally probes Fan 2 via 0x31 while under BIOS control, and always restores 0x2F=0x80.
/// </summary>
public sealed class EcWriteVerifier
{
    public const int MaxSafeStartTempC = 75;
    public const int AbortTempC = 80;

    private readonly ProbeWriteEcTransport _transport;
    private readonly bool _allowDualFanCheck;
    private readonly TimeSpan _holdDuration;
    private readonly TimeSpan _pollInterval;
    private readonly TimeSpan _biosSettleDuration;
    private readonly TimeSpan _fanSelectSettle;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly Func<TimeSpan, Task> _delay;

    public EcWriteVerifier(
        IEcTransport innerTransport,
        bool allowDualFanCheck = true,
        TimeSpan? holdDuration = null,
        TimeSpan? pollInterval = null,
        TimeSpan? biosSettleDuration = null,
        TimeSpan? fanSelectSettle = null,
        Func<DateTimeOffset>? utcNow = null,
        Func<TimeSpan, Task>? delay = null)
    {
        _transport = new ProbeWriteEcTransport(innerTransport, allowFanSelect: allowDualFanCheck);
        _allowDualFanCheck = allowDualFanCheck;
        _holdDuration = holdDuration ?? TimeSpan.FromSeconds(5);
        _pollInterval = pollInterval ?? TimeSpan.FromSeconds(1);
        _biosSettleDuration = biosSettleDuration ?? TimeSpan.FromSeconds(4);
        _fanSelectSettle = fanSelectSettle ?? TimeSpan.FromMilliseconds(150);
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        _delay = delay ?? Task.Delay;
    }

    public async Task<WriteVerificationReport> RunAsync(
        IReadOnlyList<string>? competingFanTools = null,
        CancellationToken cancellationToken = default)
    {
        var started = _utcNow();
        var steps = new List<WriteStepResult>();
        var errors = new List<string>();
        DualFanCheckResult? dualFanCheck = null;
        string? abortedReason = null;
        int? baselineRpm = null;
        string? baselineControlHex = null;
        bool wroteControl = false;
        bool biosHandbackVerified = false;

        try
        {
            if (!_transport.IsOpen)
                _transport.Open();

            if (competingFanTools is { Count: > 0 })
            {
                abortedReason = $"Competing fan tool running: {string.Join(", ", competingFanTools)}.";
                return BuildReport();
            }

            var initialControl = _transport.ReadByte(EcRegisters.FanControl);
            baselineControlHex = $"0x{initialControl:X2}";
            baselineRpm = ReadPlausibleRpm();

            if (initialControl != EcRegisters.FanControlBiosBit)
            {
                abortedReason = $"Initial 0x2F is 0x{initialControl:X2} (expected 0x80 BIOS auto); refusing write test.";
                return BuildReport();
            }

            var initialMaxTemp = ReadMaxValidTemp();
            if (initialMaxTemp is null)
            {
                abortedReason = "No valid EC temperature sensor reading; refusing write test.";
                return BuildReport();
            }

            if (initialMaxTemp >= MaxSafeStartTempC)
            {
                abortedReason = $"Initial max temperature is {initialMaxTemp} °C (>= {MaxSafeStartTempC} °C limit); cool down before testing.";
                return BuildReport();
            }

            wroteControl = true;
            var lv2 = await HoldLevelAsync("Level 2", 2, cancellationToken).ConfigureAwait(false);
            steps.Add(lv2);

            if (!lv2.AbortedForSafety && lv2.Error is null)
            {
                var lv5 = await HoldLevelAsync("Level 5", 5, cancellationToken).ConfigureAwait(false);
                steps.Add(lv5);
                if (lv5.AbortedForSafety)
                    abortedReason = $"Temperature reached >= {AbortTempC} °C during Level 5; aborted to BIOS auto.";
            }
            else if (lv2.AbortedForSafety)
            {
                abortedReason = $"Temperature reached >= {AbortTempC} °C during Level 2; aborted to BIOS auto.";
            }

            biosHandbackVerified = RestoreBiosAuto(errors);
            if (_biosSettleDuration > TimeSpan.Zero)
                await _delay(_biosSettleDuration).ConfigureAwait(false);

            var biosStep = new WriteStepResult(
                TargetLabel: "BIOS Auto (0x80)",
                TargetControlByte: EcRegisters.FanControlBiosBit,
                ReadBackHex: $"0x{_transport.ReadByte(EcRegisters.FanControl):X2}",
                MinRpm: null,
                MaxRpm: null,
                FinalRpm: ReadPlausibleRpm(),
                MaxTempC: ReadMaxValidTemp(),
                ExternalOverwriteDetected: !biosHandbackVerified,
                AbortedForSafety: false,
                Error: biosHandbackVerified ? null : "0x2F did not read back 0x80 after hand-back.");
            steps.Add(biosStep);

            if (_allowDualFanCheck && biosHandbackVerified && abortedReason is null)
                dualFanCheck = await RunDualFanCheckAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            errors.Add($"{ex.GetType().Name}: {ex.Message}");
            abortedReason ??= $"{ex.GetType().Name}: {ex.Message}";
        }
        finally
        {
            if (wroteControl && !biosHandbackVerified)
                biosHandbackVerified = RestoreBiosAuto(errors);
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
                DualFanCheck: dualFanCheck,
                BiosHandbackVerified: biosHandbackVerified,
                RpmResponded: rpmResponded,
                Errors: errors);
        }
    }

    private async Task<WriteStepResult> HoldLevelAsync(string label, byte level, CancellationToken cancellationToken)
    {
        try
        {
            _transport.WriteByte(EcRegisters.FanControl, level);
            var elapsed = TimeSpan.Zero;
            int? minRpm = null, maxRpm = null, finalRpm = null, maxTemp = null;
            byte? lastReadBack = null;
            bool externalOverwrite = false;

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                lastReadBack = _transport.ReadByte(EcRegisters.FanControl);
                if (lastReadBack != level)
                    externalOverwrite = true;

                var rpm = ReadPlausibleRpm();
                if (rpm is not null)
                {
                    finalRpm = rpm;
                    minRpm = minRpm is null ? rpm : Math.Min(minRpm.Value, rpm.Value);
                    maxRpm = maxRpm is null ? rpm : Math.Max(maxRpm.Value, rpm.Value);
                }

                var temp = ReadMaxValidTemp();
                if (temp is not null)
                {
                    maxTemp = maxTemp is null ? temp : Math.Max(maxTemp.Value, temp.Value);
                    if (temp >= AbortTempC)
                    {
                        return new WriteStepResult(label, level, $"0x{lastReadBack.Value:X2}",
                            minRpm, maxRpm, finalRpm, maxTemp, externalOverwrite, AbortedForSafety: true, Error: null);
                    }
                }

                if (elapsed >= _holdDuration)
                    break;

                var step = _pollInterval > TimeSpan.Zero ? _pollInterval : _holdDuration;
                await _delay(step).ConfigureAwait(false);
                elapsed += step;
            }

            return new WriteStepResult(
                label,
                level,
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
            return new WriteStepResult(label, level, null, null, null, null, null, false, false, $"{ex.GetType().Name}: {ex.Message}");
        }
    }

    private async Task<DualFanCheckResult> RunDualFanCheckAsync()
    {
        byte? initialSelect = null;
        bool switched = false;
        try
        {
            initialSelect = _transport.ReadByte(EcRegisters.FanSelect);
            var fan1Rpm = ReadPlausibleRpm();

            _transport.WriteByte(EcRegisters.FanSelect, EcRegisters.FanSelectFan2);
            switched = true;
            if (_fanSelectSettle > TimeSpan.Zero)
                await _delay(_fanSelectSettle).ConfigureAwait(false);

            var fan2Rpm = ReadPlausibleRpm();
            var fan2Ctrl = _transport.ReadByte(EcRegisters.FanControl);
            var dualLikely = fan2Rpm is > 0 && (fan1Rpm is null || fan2Rpm != fan1Rpm);

            return new DualFanCheckResult(
                InitialFanSelectHex: $"0x{initialSelect.Value:X2}",
                Fan1Rpm: fan1Rpm,
                Fan2Rpm: fan2Rpm,
                Fan2ControlHex: $"0x{fan2Ctrl:X2}",
                DualFanLikely: dualLikely,
                Error: null);
        }
        catch (Exception ex)
        {
            return new DualFanCheckResult(
                InitialFanSelectHex: initialSelect.HasValue ? $"0x{initialSelect.Value:X2}" : null,
                Fan1Rpm: null,
                Fan2Rpm: null,
                Fan2ControlHex: null,
                DualFanLikely: false,
                Error: $"{ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            if (switched)
            {
                try { _transport.WriteByte(EcRegisters.FanSelect, EcRegisters.FanSelectFan1); }
                catch { /* best effort restore */ }
            }
        }
    }

    private bool RestoreBiosAuto(List<string> errors)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                _transport.WriteByte(EcRegisters.FanControl, EcRegisters.FanControlBiosBit);
                if (_transport.ReadByte(EcRegisters.FanControl) == EcRegisters.FanControlBiosBit)
                    return true;
            }
            catch (Exception ex)
            {
                if (attempt == 4)
                    errors.Add($"RestoreBiosAuto: {ex.GetType().Name}: {ex.Message}");
            }
        }
        return false;
    }

    private int? ReadPlausibleRpm()
    {
        var lo = _transport.ReadByte(EcRegisters.FanRpmLow);
        var hi = _transport.ReadByte(EcRegisters.FanRpmHigh);
        var rpm = lo | (hi << 8);
        return rpm <= EcRegisters.MaxPlausibleRpm ? rpm : null;
    }

    private int? ReadMaxValidTemp()
    {
        int? max = null;
        foreach (var sensor in EcSensors.All)
        {
            var raw = _transport.ReadByte(sensor.Register);
            if (raw is > 0 and < 128 && (max is null || raw > max))
                max = raw;
        }
        return max;
    }
}
