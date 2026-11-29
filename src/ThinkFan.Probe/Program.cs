using System.IO.Compression;
using System.Management;
using System.Text.Json;
using System.Text.Json.Serialization;
using ThinkFan.Probe;

var outputDirectory = Environment.CurrentDirectory;
var reportPath = Path.Combine(outputDirectory, "probe-report.json");
var zipPath = Path.Combine(outputDirectory, "probe-report.zip");
var metadata = ReadMachineMetadata();
var runner = new EcProbeRunner(EcProbeRunner.CreateDefaultCandidates());
var probe = await runner.RunAsync();
var report = new DiagnosticReport(metadata.Model, metadata.BiosVersion, probe,
    metadata.Errors);
var jsonOptions = new JsonSerializerOptions
{
    WriteIndented = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.Never,
};
await File.WriteAllTextAsync(reportPath, JsonSerializer.Serialize(report, jsonOptions));
if (File.Exists(zipPath)) File.Delete(zipPath);
using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
    archive.CreateEntryFromFile(reportPath, Path.GetFileName(reportPath), CompressionLevel.Optimal);
Console.WriteLine($"Wrote {reportPath}");
Console.WriteLine($"Wrote {zipPath}");
Console.WriteLine($"Transport: {probe.TransportWorked ?? "none"}; samples: {probe.Samples.Count}; errors: {probe.TransportErrors.Count + probe.Errors.Count + metadata.Errors.Count}");

static (string? Model, string? BiosVersion, IReadOnlyList<string> Errors) ReadMachineMetadata()
{
    var errors = new List<string>();
    string? model = null;
    string? biosVersion = null;
    try
    {
        using var searcher = new ManagementObjectSearcher("SELECT Model FROM Win32_ComputerSystem");
        using var results = searcher.Get();
        model = results.Cast<ManagementObject>().FirstOrDefault()?["Model"]?.ToString();
    }
    catch (Exception ex) { errors.Add($"Win32_ComputerSystem: {ex.GetType().Name}: {ex.Message}"); }

    try
    {
        using var searcher = new ManagementObjectSearcher("SELECT SMBIOSBIOSVersion FROM Win32_BIOS");
        using var results = searcher.Get();
        biosVersion = results.Cast<ManagementObject>().FirstOrDefault()?["SMBIOSBIOSVersion"]?.ToString();
    }
    catch (Exception ex) { errors.Add($"Win32_BIOS: {ex.GetType().Name}: {ex.Message}"); }
    return (model, biosVersion, errors);
}

internal sealed record DiagnosticReport(
    string? MachineModel,
    string? BiosVersion,
    EcProbeReport Probe,
    IReadOnlyList<string> MetadataErrors);
