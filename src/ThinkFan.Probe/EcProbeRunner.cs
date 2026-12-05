using System.Diagnostics;
using System.Security.Cryptography;
using ThinkFan.Core.Ec;
using ThinkFan.Core.Hardware;

namespace ThinkFan.Probe;

public sealed record EcTransportCandidate(
    string Name,
    Func<IEcTransport> Create,
    string? ModuleName = null,
    string? ExpectedModuleSha256 = null);

public sealed record EcProbeSample(
    int Index,
    DateTimeOffset TimestampUtc,
    double ElapsedMilliseconds,
    byte? FanRpmLow,
    byte? FanRpmHigh,
    int? FanRpm,
    IReadOnlyDictionary<string, byte?> Temperatures,
    byte? FanControl,
    byte? FanSelect,
    IReadOnlyList<string> Errors);

public sealed record EcProbeReport(
    DateTimeOffset StartedUtc,
    DateTimeOffset FinishedUtc,
    double DurationMilliseconds,
    string? TransportWorked,
    IReadOnlyList<TransportProbeResult> TransportProbes,
    IReadOnlyList<string> TransportErrors,
    IReadOnlyList<EcProbeSample> Samples,
    IReadOnlyList<SensorSummary> SensorSummaries,
    TimingSummary Timing,
    ControlSummary Control,
    IReadOnlyList<string> Errors);

/// <summary>Read-only sample loop and transport fallback, injectable for offline tests.</summary>
public sealed class EcProbeRunner
{
    private readonly IReadOnlyList<EcTransportCandidate> _candidates;
    private readonly int _sampleCount;
    private readonly TimeSpan _sampleInterval;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly Func<TimeSpan, Task> _delay;

    public EcProbeRunner(
        IReadOnlyList<EcTransportCandidate> candidates,
        int sampleCount = 15,
        TimeSpan? sampleInterval = null,
        Func<DateTimeOffset>? utcNow = null,
        Func<TimeSpan, Task>? delay = null)
    {
        if (candidates is null || candidates.Count == 0)
            throw new ArgumentException("At least one transport candidate is required.", nameof(candidates));
        if (sampleCount < 1)
            throw new ArgumentOutOfRangeException(nameof(sampleCount));
        _candidates = candidates;
        _sampleCount = sampleCount;
        _sampleInterval = sampleInterval ?? TimeSpan.FromMilliseconds(1500);
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        _delay = delay ?? Task.Delay;
    }

    public static IReadOnlyList<EcTransportCandidate> CreateDefaultCandidates() =>
        new[]
        {
            Candidate(EcPortLayout.Type1ThinkPad, PawnIoPortIo.ThinkPadEcModule, PawnIoPortIo.ThinkPadEcModuleSha256),
            Candidate(EcPortLayout.Type2Classic, PawnIoPortIo.AcpiEcModule, PawnIoPortIo.AcpiEcModuleSha256),
        };

    private static EcTransportCandidate Candidate(EcPortLayout layout, string moduleName, string expectedSha256) => new(
        layout.Name,
        () => new AcpiEcTransport(
            new PawnIoPortIo(layout, expectedModuleSha256: expectedSha256),
            new EcTransportOptions { Layouts = new[] { layout } }),
        moduleName,
        expectedSha256);

    public async Task<EcProbeReport> RunAsync(CancellationToken cancellationToken = default)
    {
        var started = _utcNow();
        var timer = Stopwatch.StartNew();
        var transportProbes = new List<TransportProbeResult>(_candidates.Count);
        var transportErrors = new List<string>();
        var reportErrors = new List<string>();
        ReadOnlyEcTransport? selectedTransport = null;
        string? worked = null;

        // Probe EVERY candidate so we learn whether Type1, Type2, or both work on this model.
        foreach (var candidate in _candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (moduleFound, shaMatched) = CheckModuleFile(candidate.ModuleName, candidate.ExpectedModuleSha256);
            IEcTransport? inner = null;
            ReadOnlyEcTransport? readOnly = null;
            try
            {
                inner = candidate.Create();
                readOnly = new ReadOnlyEcTransport(inner);
                readOnly.Open();
                var initialControl = readOnly.ReadByte(EcRegisters.FanControl);
                transportProbes.Add(new TransportProbeResult(
                    LayoutName: candidate.Name,
                    ModuleName: candidate.ModuleName ?? "custom",
                    ModuleFound: moduleFound,
                    ModuleSha256Matched: shaMatched,
                    Succeeded: true,
                    InitialFanControlHex: $"0x{initialControl:X2}",
                    Error: null));

                if (selectedTransport is null)
                {
                    selectedTransport = readOnly;
                    worked = string.IsNullOrWhiteSpace(inner.Name) ? candidate.Name : inner.Name;
                    readOnly = null; // Ownership transferred to selectedTransport.
                }
            }
            catch (Exception ex)
            {
                var err = $"{candidate.Name}: {ex.GetType().Name}: {ex.Message}";
                transportErrors.Add(err);
                transportProbes.Add(new TransportProbeResult(
                    LayoutName: candidate.Name,
                    ModuleName: candidate.ModuleName ?? "custom",
                    ModuleFound: moduleFound,
                    ModuleSha256Matched: shaMatched,
                    Succeeded: false,
                    InitialFanControlHex: null,
                    Error: $"{ex.GetType().Name}: {ex.Message}"));
            }
            finally
            {
                if (readOnly is not null)
                    readOnly.Dispose();
                else if (selectedTransport is null)
                    inner?.Dispose();
            }
        }

        var samples = new List<EcProbeSample>(_sampleCount);
        if (selectedTransport is null)
        {
            reportErrors.Add("No transport candidate could read the EC.");
        }
        else
        {
            using (selectedTransport)
            {
                for (var index = 0; index < _sampleCount; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var sampleTimer = Stopwatch.StartNew();
                    var errors = new List<string>();
                    byte? low = Read(selectedTransport, EcRegisters.FanRpmLow, "fan_rpm_low", errors);
                    byte? high = Read(selectedTransport, EcRegisters.FanRpmHigh, "fan_rpm_high", errors);
                    int? rpm = low.HasValue && high.HasValue ? low.Value | (high.Value << 8) : null;
                    var temperatures = new Dictionary<string, byte?>(EcSensors.All.Count);
                    foreach (var sensor in EcSensors.All)
                        temperatures[$"0x{sensor.Register:X2}"] = Read(selectedTransport, sensor.Register, $"temperature_0x{sensor.Register:X2}", errors);
                    var fanControl = Read(selectedTransport, EcRegisters.FanControl, "fan_control", errors);
                    var fanSelect = Read(selectedTransport, EcRegisters.FanSelect, "fan_select", errors);
                    sampleTimer.Stop();
                    samples.Add(new EcProbeSample(
                        index + 1,
                        _utcNow(),
                        sampleTimer.Elapsed.TotalMilliseconds,
                        low,
                        high,
                        rpm,
                        temperatures,
                        fanControl,
                        fanSelect,
                        errors));

                    if (index + 1 < _sampleCount && _sampleInterval > TimeSpan.Zero)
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
            BuildSensorSummaries(samples),
            BuildTimingSummary(samples),
            BuildControlSummary(samples),
            reportErrors);
    }

    private static byte? Read(IEcTransport transport, byte register, string field, List<string> errors)
    {
        try { return transport.ReadByte(register); }
        catch (Exception ex)
        {
            errors.Add($"{field}: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    private static (bool Found, bool? ShaMatched) CheckModuleFile(string? moduleName, string? expectedSha256)
    {
        if (string.IsNullOrWhiteSpace(moduleName))
            return (true, null);

        var path = PawnIoPortIo.ResolveModule(moduleName);
        if (!File.Exists(path))
            return (false, null);

        if (string.IsNullOrWhiteSpace(expectedSha256))
            return (true, null);

        try
        {
            var actual = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
            return (true, actual.Equals(expectedSha256, StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return (true, false);
        }
    }

    internal static IReadOnlyList<SensorSummary> BuildSensorSummaries(IReadOnlyList<EcProbeSample> samples)
    {
        var summaries = new List<SensorSummary>(EcSensors.All.Count);
        foreach (var sensor in EcSensors.All)
        {
            var key = $"0x{sensor.Register:X2}";
            var validValues = new List<int>();
            var absent = 0;

            foreach (var sample in samples)
            {
                if (sample.Temperatures.TryGetValue(key, out var raw) && raw is > 0 and < 128)
                    validValues.Add(raw.Value);
                else
                    absent++;
            }

            summaries.Add(new SensorSummary(
                RegisterHex: key,
                Name: sensor.Name,
                ValidSamples: validValues.Count,
                AbsentSamples: absent,
                MinCelsius: validValues.Count > 0 ? validValues.Min() : null,
                MaxCelsius: validValues.Count > 0 ? validValues.Max() : null,
                DistinctValueCount: validValues.Distinct().Count()));
        }
        return summaries;
    }

    internal static TimingSummary BuildTimingSummary(IReadOnlyList<EcProbeSample> samples)
    {
        if (samples.Count == 0)
            return new TimingSummary(0, 0, 0, 0);

        var sorted = samples.Select(s => s.ElapsedMilliseconds).OrderBy(x => x).ToArray();
        var mid = sorted.Length / 2;
        var median = sorted.Length % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2.0;
        var errorCount = samples.Sum(s => s.Errors.Count);
        return new TimingSummary(Math.Round(sorted[0], 2), Math.Round(median, 2), Math.Round(sorted[^1], 2), errorCount);
    }

    internal static ControlSummary BuildControlSummary(IReadOnlyList<EcProbeSample> samples)
    {
        var controls = samples
            .Where(s => s.FanControl.HasValue)
            .Select(s => $"0x{s.FanControl!.Value:X2}")
            .Distinct(StringComparer.Ordinal)
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToArray();

        var selects = samples
            .Where(s => s.FanSelect.HasValue)
            .Select(s => $"0x{s.FanSelect!.Value:X2}")
            .Distinct(StringComparer.Ordinal)
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToArray();

        var plausibleRpms = samples
            .Where(s => s.FanRpm is >= 0 and <= EcRegisters.MaxPlausibleRpm)
            .Select(s => s.FanRpm!.Value)
            .ToArray();

        var implausibleCount = samples.Count(s => s.FanRpm > EcRegisters.MaxPlausibleRpm);
        var alwaysBiosAuto = samples.Count > 0 && samples.All(s => s.FanControl == EcRegisters.FanControlBiosBit);

        return new ControlSummary(
            ObservedControlsHex: controls,
            AlwaysBiosAuto: alwaysBiosAuto,
            ObservedFanSelectHex: selects,
            RpmMin: plausibleRpms.Length > 0 ? plausibleRpms.Min() : null,
            RpmMax: plausibleRpms.Length > 0 ? plausibleRpms.Max() : null,
            ImplausibleRpmCount: implausibleCount);
    }
}
