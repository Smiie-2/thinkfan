using System.Text.Json;
using Xunit;
using ThinkFan.Probe;

namespace ThinkFan.Probe.Tests;

public sealed class MarkdownSummaryBuilderTests
{
    [Fact]
    public void Builds_markdown_and_json_without_pii()
    {
        var report = new DiagnosticReport(
            SchemaVersion: 2,
            ToolVersion: "0.4.0",
            GeneratedUtc: new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero),
            Mode: "read-only",
            Machine: new MachineMetadata(
                Manufacturer: "LENOVO",
                SystemFamily: "ThinkPad T14 Gen 5",
                Model: "21ML0000US",
                ModelPrefix: "21ML",
                SystemSkuNumber: "LENOVO_MT_21ML",
                BaseBoardProduct: "21ML0000US",
                BiosVersion: "N47ET10W (1.00 )",
                BiosReleaseDate: "20260101",
                EcMajorVersion: 1,
                EcMinorVersion: 10,
                CpuName: "Intel Core Ultra 7",
                OsVersion: "Microsoft Windows NT 10.0.26100.0",
                OsArchitecture: "X64",
                IsElevated: true,
                PawnIoServiceState: "Running",
                PawnIoLibVersion: "2.2.0",
                Errors: Array.Empty<string>()),
            Environment: new EnvironmentSnapshot(
                CompetingFanTools: Array.Empty<string>(),
                ThermalServices: new[] { new ThermalServiceStatus("LITSSVC", "Running", "Auto") },
                Errors: Array.Empty<string>()),
            TransportProbes: new[]
            {
                new TransportProbeResult("ACPI_EC_TYPE1", "LpcThinkpadEC.bin", true, true, false, null, "Timeout"),
                new TransportProbeResult("ACPI_EC_TYPE2", "LpcACPIEC.bin", true, true, true, "0x80", null),
            },
            Probe: null,
            WriteVerification: null,
            Notes: Array.Empty<string>());

        var md = MarkdownSummaryBuilder.Build(report);
        var json = JsonSerializer.Serialize(report);

        Assert.Contains("21ML0000US", md);
        Assert.Contains("ACPI_EC_TYPE2", md);
        Assert.Contains("LITSSVC", md);
        Assert.DoesNotContain("SerialNumber", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Environment.UserName, json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Environment.MachineName, json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Environment.UserName, md, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Environment.MachineName, md, StringComparison.OrdinalIgnoreCase);
    }
}
