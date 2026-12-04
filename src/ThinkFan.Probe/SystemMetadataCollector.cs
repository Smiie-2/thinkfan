using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.Principal;
using ThinkFan.Core.Hardware;

namespace ThinkFan.Probe;

/// <summary>Collects PII-free hardware, BIOS/EC, PawnIO, and thermal-service metadata.</summary>
public static class SystemMetadataCollector
{
    private static readonly string[] ThermalServiceNames =
    [
        "LITSSVC",
        "LenovoVantageService",
        "ImControllerService",
        "esifsvc",
        "PawnIO",
    ];

    public static (MachineMetadata Machine, EnvironmentSnapshot Environment) Collect()
    {
        var machineErrors = new List<string>();
        var envErrors = new List<string>();

        string? manufacturer = null, systemFamily = null, model = null, sku = null;
        QueryWmi("Win32_ComputerSystem",
            "SELECT Manufacturer, SystemFamily, Model, SystemSKUNumber FROM Win32_ComputerSystem",
            obj =>
            {
                manufacturer = Clean(obj["Manufacturer"]);
                systemFamily = Clean(obj["SystemFamily"]);
                model = Clean(obj["Model"]);
                sku = Clean(obj["SystemSKUNumber"]);
            },
            machineErrors);

        string? baseBoardProduct = null;
        QueryWmi("Win32_BaseBoard", "SELECT Product FROM Win32_BaseBoard",
            obj => baseBoardProduct = Clean(obj["Product"]), machineErrors);

        string? biosVersion = null, biosDate = null;
        int? ecMajor = null, ecMinor = null;
        QueryWmi("Win32_BIOS",
            "SELECT SMBIOSBIOSVersion, ReleaseDate, EmbeddedControllerMajorVersion, EmbeddedControllerMinorVersion FROM Win32_BIOS",
            obj =>
            {
                biosVersion = Clean(obj["SMBIOSBIOSVersion"]);
                biosDate = Clean(obj["ReleaseDate"]);
                ecMajor = ToNullableInt(obj["EmbeddedControllerMajorVersion"]);
                ecMinor = ToNullableInt(obj["EmbeddedControllerMinorVersion"]);
            },
            machineErrors);

        string? cpuName = null;
        QueryWmi("Win32_Processor", "SELECT Name FROM Win32_Processor",
            obj => cpuName = Clean(obj["Name"]), machineErrors);

        var thermalServices = CollectThermalServices(envErrors);
        var pawnIoState = thermalServices.FirstOrDefault(s =>
            s.Name.Equals("PawnIO", StringComparison.OrdinalIgnoreCase))?.State ?? "NotInstalled";

        string? pawnIoLibVersion = null;
        try
        {
            var ver = PawnIoPortIo.LibraryVersion;
            pawnIoLibVersion = $"{ver >> 16}.{(ver >> 8) & 0xFF}.{ver & 0xFF}";
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            pawnIoLibVersion = null;
        }
        catch (Exception ex)
        {
            machineErrors.Add($"PawnIOLib: {ex.GetType().Name}: {ex.Message}");
        }

        var prefix = model is { Length: >= 4 } ? model[..4].ToUpperInvariant() : null;
        var machine = new MachineMetadata(
            Manufacturer: manufacturer,
            SystemFamily: systemFamily,
            Model: model,
            ModelPrefix: prefix,
            SystemSkuNumber: sku,
            BaseBoardProduct: baseBoardProduct,
            BiosVersion: biosVersion,
            BiosReleaseDate: biosDate,
            EcMajorVersion: ecMajor,
            EcMinorVersion: ecMinor,
            CpuName: cpuName,
            OsVersion: Environment.OSVersion.VersionString,
            OsArchitecture: RuntimeInformation.OSArchitecture.ToString(),
            IsElevated: IsRunningElevated(),
            PawnIoServiceState: pawnIoState,
            PawnIoLibVersion: pawnIoLibVersion,
            Errors: machineErrors);

        var competing = FindCompetingFanTools(envErrors);
        return (machine, new EnvironmentSnapshot(competing, thermalServices, envErrors));
    }

    public static IReadOnlyList<string> FindCompetingFanTools(List<string>? errors = null)
    {
        var found = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var proc in Process.GetProcesses())
            {
                try
                {
                    if (IsCompetingToolName(proc.ProcessName))
                        found.Add(proc.ProcessName);
                }
                catch
                {
                    // Ignore inaccessible processes.
                }
                finally
                {
                    proc.Dispose();
                }
            }
        }
        catch (Exception ex)
        {
            errors?.Add($"Processes: {ex.GetType().Name}: {ex.Message}");
        }
        return found.ToList();
    }

    public static bool IsCompetingToolName(string name) =>
        name.StartsWith("tpfanctrl", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("tpfancontrol", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("thinkpadfancontrol", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("FanControl", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("nbfc", StringComparison.OrdinalIgnoreCase);

    private static IReadOnlyList<ThermalServiceStatus> CollectThermalServices(List<string> errors)
    {
        var results = new List<ThermalServiceStatus>();
        try
        {
            var filter = string.Join(" OR ", ThermalServiceNames.Select(n => $"Name='{n}'"));
            using var searcher = new ManagementObjectSearcher($"SELECT Name, State, StartMode FROM Win32_Service WHERE {filter}");
            using var collection = searcher.Get();
            foreach (ManagementObject obj in collection)
            {
                var name = Clean(obj["Name"]);
                if (name is not null)
                    results.Add(new ThermalServiceStatus(name, Clean(obj["State"]) ?? "Unknown", Clean(obj["StartMode"])));
            }
        }
        catch (Exception ex)
        {
            errors.Add($"Win32_Service: {ex.GetType().Name}: {ex.Message}");
        }
        return results.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static void QueryWmi(string label, string query, Action<ManagementObject> read, List<string> errors)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(query);
            using var results = searcher.Get();
            var first = results.Cast<ManagementObject>().FirstOrDefault();
            if (first is not null)
                read(first);
        }
        catch (Exception ex)
        {
            errors.Add($"{label}: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static bool IsRunningElevated()
    {
        if (!OperatingSystem.IsWindows()) return false;
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static string? Clean(object? value)
    {
        var s = value?.ToString()?.Trim();
        return string.IsNullOrEmpty(s) ? null : s;
    }

    private static int? ToNullableInt(object? value) =>
        value is null ? null : int.TryParse(value.ToString(), out var i) ? i : null;
}
