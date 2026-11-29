using System.Diagnostics;
using ThinkFan.Core.Ec;
using ThinkFan.Core.Hardware;

namespace ThinkFan.Probe;

public sealed record EcTransportCandidate(string Name, Func<IEcTransport> Create);

public sealed record EcProbeSample(
    int Index,
    DateTimeOffset TimestampUtc,
    double ElapsedMilliseconds,
    byte? FanRpmLow,
    byte? FanRpmHigh,
    int? FanRpm,
    IReadOnlyDictionary<string, byte?> Temperatures,
    byte? FanControl,
    IReadOnlyList<string> Errors);

public sealed record EcProbeReport(
    DateTimeOffset StartedUtc,
    DateTimeOffset FinishedUtc,
    double DurationMilliseconds,
    string? TransportWorked,
    IReadOnlyList<string> TransportErrors,
    IReadOnlyList<EcProbeSample> Samples,
    IReadOnlyList<string> Errors);

/// <summary>Read-only sample loop and transport fallback, injectable for offline tests.</summary>
public sealed class EcProbeRunner
{
    private static readonly byte[] TemperatureRegisters = Enumerable.Range(0x78, 8).Select(x => (byte)x).ToArray();
    private readonly IReadOnlyList<EcTransportCandidate> _candidates;
    private readonly int _sampleCount;
    private readonly TimeSpan _sampleInterval;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly Func<TimeSpan, Task> _delay;

    public EcProbeRunner(
        IReadOnlyList<EcTransportCandidate> candidates,
        int sampleCount = 30,
        TimeSpan? sampleInterval = null,
        Func<DateTimeOffset>? utcNow = null,
        Func<TimeSpan, Task>? delay = null)
    {
        if (candidates is null || candidates.Count == 0) throw new ArgumentException("At least one transport candidate is required.", nameof(candidates));
        if (sampleCount < 1) throw new ArgumentOutOfRangeException(nameof(sampleCount));
        _candidates = candidates;
        _sampleCount = sampleCount;
        _sampleInterval = sampleInterval ?? TimeSpan.FromSeconds(2);
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        _delay = delay ?? Task.Delay;
    }

    public static IReadOnlyList<EcTransportCandidate> CreateDefaultCandidates() =>
        new[]
        {
            Candidate(EcPortLayout.Type1ThinkPad),
            Candidate(EcPortLayout.Type2Classic),
        };

    private static EcTransportCandidate Candidate(EcPortLayout layout) => new(
        layout.Name,
        () => new AcpiEcTransport(
            new PawnIoPortIo(layout),
            new EcTransportOptions { Layouts = new[] { layout } }));

    public async Task<EcProbeReport> RunAsync(CancellationToken cancellationToken = default)
    {
        var started = _utcNow();
        var timer = Stopwatch.StartNew();
        var transportErrors = new List<string>();
        var reportErrors = new List<string>();
        ReadOnlyEcTransport? transport = null;
        string? worked = null;

        foreach (var candidate in _candidates)
        {
            IEcTransport? inner = null;
            try
            {
                inner = candidate.Create();
                var readOnly = new ReadOnlyEcTransport(inner);
                readOnly.Open();
                _ = readOnly.ReadByte(0x2F); // prove an actual register read works before selecting it
                transport = readOnly;
                worked = string.IsNullOrWhiteSpace(inner.Name) ? candidate.Name : inner.Name;
                break;
            }
            catch (Exception ex)
            {
                transportErrors.Add($"{candidate.Name}: {ex.GetType().Name}: {ex.Message}");
                inner?.Dispose();
            }
        }

        var samples = new List<EcProbeSample>(_sampleCount);
        if (transport is null)
        {
            reportErrors.Add("No transport candidate could read the EC.");
        }
        else
        {
            using (transport)
            {
                for (var index = 0; index < _sampleCount; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var sampleTimer = Stopwatch.StartNew();
                    var errors = new List<string>();
                    byte? low = Read(0x84, "fan_rpm_low", errors);
                    byte? high = Read(0x85, "fan_rpm_high", errors);
                    int? rpm = low.HasValue && high.HasValue ? low.Value | (high.Value << 8) : null;
                    var temperatures = new Dictionary<string, byte?>();
                    foreach (var register in TemperatureRegisters)
                        temperatures[$"0x{register:X2}"] = Read(register, $"temperature_0x{register:X2}", errors);
                    var fanControl = Read(0x2F, "fan_control", errors);
                    sampleTimer.Stop();
                    samples.Add(new EcProbeSample(index + 1, _utcNow(), sampleTimer.Elapsed.TotalMilliseconds,
                        low, high, rpm, temperatures, fanControl, errors));

                    if (index + 1 < _sampleCount && _sampleInterval > TimeSpan.Zero)
                        await _delay(_sampleInterval).ConfigureAwait(false);
                }
            }
        }

        timer.Stop();
        var finished = _utcNow();
        return new EcProbeReport(started, finished, timer.Elapsed.TotalMilliseconds, worked,
            transportErrors, samples, reportErrors);

        byte? Read(byte register, string field, List<string> errors)
        {
            try { return transport!.ReadByte(register); }
            catch (Exception ex)
            {
                errors.Add($"{field}: {ex.GetType().Name}: {ex.Message}");
                return null;
            }
        }
    }
}
