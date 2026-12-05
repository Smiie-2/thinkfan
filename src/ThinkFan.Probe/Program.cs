using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using ThinkFan.Core.Ec;
using ThinkFan.Core.Simulation;

namespace ThinkFan.Probe;

internal static class Program
{
    private const int SchemaVersion = 2;

    public static async Task<int> Main(string[] args)
    {
        if (!TryParseArgs(args, out var opts, out var parseError))
        {
            Console.Error.WriteLine(parseError);
            return 2;
        }

        if (opts.WriteTest && !opts.ConfirmWriteTest)
        {
            Console.Error.WriteLine("Refusing --write-test without explicit --confirm-write-test acknowledgement.");
            return 2;
        }

        var toolVersion = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.4.0";
        Directory.CreateDirectory(opts.OutputDirectory);

        var (machine, environment) = opts.Simulate
            ? CreateSimulatedMetadata()
            : SystemMetadataCollector.Collect();

        EcProbeReport? probeReport = null;
        WriteVerificationReport? writeReport = null;
        var notes = new List<string>();
        string mode;

        if (opts.WmiOnly)
        {
            mode = "wmi-only";
            notes.Add("WMI-only mode: EC probing was skipped.");
        }
        else if (opts.Simulate)
        {
            mode = opts.WriteTest ? "simulated+write-test" : "simulated";
            var ecu = new SimulatedEc(new SimulatedEcOptions
            {
                DttOverrideInterval = null,
                IdleTemperatureC = 42,
                InitialFanControl = EcRegisters.FanControlBiosBit,
            });
            var runner = new EcProbeRunner(
                new[]
                {
                    new EcTransportCandidate("ACPI_EC_TYPE1", () => new FakeEcTransport { FailAllReads = true }, "LpcThinkpadEC.bin"),
                    new EcTransportCandidate("ACPI_EC_TYPE2", () => new FakeEcTransport(ecu), "LpcACPIEC.bin"),
                },
                sampleCount: opts.Samples,
                sampleInterval: TimeSpan.FromMilliseconds(Math.Min(opts.IntervalMs, 50)));
            probeReport = await runner.RunAsync();

            if (opts.WriteTest)
            {
                using var writeSimEc = new FakeEcTransport(ecu);
                var verifier = new EcWriteVerifier(
                    writeSimEc,
                    allowDualFanCheck: !opts.NoFan2Check,
                    holdDuration: TimeSpan.FromMilliseconds(40),
                    pollInterval: TimeSpan.FromMilliseconds(20),
                    biosSettleDuration: TimeSpan.FromMilliseconds(20),
                    fanSelectSettle: TimeSpan.FromMilliseconds(10),
                    delay: ts => { ecu.Advance(TimeSpan.FromSeconds(1)); return Task.Delay(ts); });
                writeReport = await verifier.RunAsync(environment.CompetingFanTools);
            }
        }
        else if (OperatingSystem.IsLinux())
        {
            mode = opts.WriteTest ? "linux-read-only+write-test" : "linux-read-only";
            var linuxRunner = new LinuxAcpiProbeRunner(
                sampleCount: opts.Samples,
                sampleInterval: TimeSpan.FromMilliseconds(opts.IntervalMs));
            probeReport = await linuxRunner.RunReadOnlyAsync();

            if (opts.WriteTest && probeReport.TransportWorked is not null)
            {
                writeReport = await linuxRunner.RunWriteVerificationAsync(environment.CompetingFanTools);
            }
            else if (opts.WriteTest)
            {
                notes.Add("Write test skipped because thinkpad_acpi telemetry failed during read-only probing.");
            }
        }
        else
        {
            mode = opts.WriteTest ? "read-only+write-test" : "read-only";
            var runner = new EcProbeRunner(
                EcProbeRunner.CreateDefaultCandidates(),
                sampleCount: opts.Samples,
                sampleInterval: TimeSpan.FromMilliseconds(opts.IntervalMs));
            probeReport = await runner.RunAsync();

            if (opts.WriteTest && probeReport.TransportWorked is not null)
            {
                var workingCandidate = EcProbeRunner.CreateDefaultCandidates()
                    .FirstOrDefault(c => probeReport.TransportProbes.Any(p => p.Succeeded && p.LayoutName == c.Name));
                if (workingCandidate is not null)
                {
                    using var writeTransport = workingCandidate.Create();
                    var verifier = new EcWriteVerifier(writeTransport, allowDualFanCheck: !opts.NoFan2Check);
                    writeReport = await verifier.RunAsync(environment.CompetingFanTools);
                }
            }
            else if (opts.WriteTest)
            {
                notes.Add("Write test skipped because no EC transport succeeded during read-only probing.");
            }
        }

        var report = new DiagnosticReport(
            SchemaVersion: SchemaVersion,
            ToolVersion: toolVersion,
            GeneratedUtc: DateTimeOffset.UtcNow,
            Mode: mode,
            Machine: machine,
            Environment: environment,
            TransportProbes: probeReport?.TransportProbes ?? Array.Empty<TransportProbeResult>(),
            Probe: probeReport,
            WriteVerification: writeReport,
            Notes: notes);

        var safeModel = SanitizeFileSegment(machine.Model ?? "unknown");
        var stamp = report.GeneratedUtc.ToString("yyyyMMdd-HHmmss'Z'");
        var baseName = $"thinkpad-probe-{safeModel}-{stamp}";
        var jsonPath = Path.Combine(opts.OutputDirectory, $"{baseName}.json");
        var mdPath = Path.Combine(opts.OutputDirectory, $"{baseName}.md");
        var zipPath = Path.Combine(opts.OutputDirectory, $"{baseName}.zip");

        var jsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        };
        await File.WriteAllTextAsync(jsonPath, JsonSerializer.Serialize(report, jsonOptions));
        await File.WriteAllTextAsync(mdPath, MarkdownSummaryBuilder.Build(report));

        if (File.Exists(zipPath)) File.Delete(zipPath);
        using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            archive.CreateEntryFromFile(jsonPath, Path.GetFileName(jsonPath), CompressionLevel.Optimal);
            archive.CreateEntryFromFile(mdPath, Path.GetFileName(mdPath), CompressionLevel.Optimal);
        }

        Console.WriteLine($"JSON: {jsonPath}");
        Console.WriteLine($"MD:   {mdPath}");
        Console.WriteLine($"ZIP:  {zipPath}");
        Console.WriteLine(
            $"Summary: model={machine.Model ?? "unknown"}, transport={probeReport?.TransportWorked ?? "none"}, " +
            $"samples={probeReport?.Samples.Count ?? 0}, alwaysBios={probeReport?.Control.AlwaysBiosAuto}, " +
            $"maxTempC={probeReport?.SensorSummaries.Max(s => s.MaxCelsius)?.ToString() ?? "n/a"}, " +
            $"writeTest={(writeReport is null ? "skipped" : $"biosRestored={writeReport.BiosHandbackVerified}, rpmResponded={writeReport.RpmResponded}")}");

        return 0;
    }

    private static (MachineMetadata, EnvironmentSnapshot) CreateSimulatedMetadata() =>
        (new MachineMetadata(
                Manufacturer: "LENOVO",
                SystemFamily: "ThinkPad E14 Gen 6 (Simulated)",
                Model: "21M7CTO1WW",
                ModelPrefix: "21M7",
                SystemSkuNumber: "LENOVO_MT_21M7_BU_Think_FM_ThinkPad E14 Gen 6",
                BaseBoardProduct: "21M7CTO1WW",
                BiosVersion: "R2JET48W(1.25 )",
                BiosReleaseDate: "20250101000000.000000+000",
                EcMajorVersion: 1,
                EcMinorVersion: 25,
                CpuName: "Simulated x64 Processor",
                OsVersion: Environment.OSVersion.VersionString,
                OsArchitecture: "X64",
                IsElevated: false,
                PawnIoServiceState: "Simulated",
                PawnIoLibVersion: "2.2.0",
                Errors: Array.Empty<string>()),
            new EnvironmentSnapshot(
                CompetingFanTools: Array.Empty<string>(),
                ThermalServices: new[] { new ThermalServiceStatus("LITSSVC", "Running", "Auto") },
                Errors: Array.Empty<string>()));

    private static string SanitizeFileSegment(string raw)
    {
        var chars = raw.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray();
        var s = new string(chars).Trim('_');
        return string.IsNullOrEmpty(s) ? "unknown" : s;
    }

    private sealed record CliOptions(
        string OutputDirectory,
        int Samples,
        int IntervalMs,
        bool WmiOnly,
        bool WriteTest,
        bool ConfirmWriteTest,
        bool NoFan2Check,
        bool Simulate);

    private static bool TryParseArgs(string[] args, out CliOptions options, out string error)
    {
        var outDir = Environment.CurrentDirectory;
        var samples = 15;
        var intervalMs = 1500;
        var wmiOnly = false;
        var writeTest = false;
        var confirmWriteTest = false;
        var noFan2Check = false;
        var simulate = false;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--out":
                    if (i + 1 >= args.Length) { options = null!; error = "Missing value for --out."; return false; }
                    outDir = args[++i];
                    break;
                case "--samples":
                    if (i + 1 >= args.Length || !int.TryParse(args[++i], out samples) || samples < 1)
                    { options = null!; error = "Invalid --samples value."; return false; }
                    break;
                case "--interval-ms":
                    if (i + 1 >= args.Length || !int.TryParse(args[++i], out intervalMs) || intervalMs < 0)
                    { options = null!; error = "Invalid --interval-ms value."; return false; }
                    break;
                case "--wmi-only":
                    wmiOnly = true;
                    break;
                case "--write-test":
                    writeTest = true;
                    break;
                case "--confirm-write-test":
                    confirmWriteTest = true;
                    break;
                case "--no-fan2-check":
                    noFan2Check = true;
                    break;
                case "--simulate":
                    simulate = true;
                    break;
                default:
                    options = null!;
                    error = $"Unknown option: {args[i]}";
                    return false;
            }
        }

        options = new CliOptions(outDir, samples, intervalMs, wmiOnly, writeTest, confirmWriteTest, noFan2Check, simulate);
        error = string.Empty;
        return true;
    }
}
