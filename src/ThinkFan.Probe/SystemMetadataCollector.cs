using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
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

    private static readonly string[] LinuxThermalUnitNames =
    [
        "thermald",
        "thinkfan",
        "zcfan",
        "nbfc_service",
        "power-profiles-daemon",
        "tlp",
    ];

    public static (MachineMetadata Machine, EnvironmentSnapshot Environment) Collect()
    {
        if (OperatingSystem.IsLinux())
        {
            return CollectLinux();
        }

        if (OperatingSystem.IsWindows())
        {
            return CollectWindows();
        }

        throw new PlatformNotSupportedException("ThinkFan.Probe supports Windows and Linux only.");
    }

    [SupportedOSPlatform("windows")]
    private static (MachineMetadata Machine, EnvironmentSnapshot Environment) CollectWindows()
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

    [SupportedOSPlatform("linux")]
    internal static (MachineMetadata Machine, EnvironmentSnapshot Environment) CollectLinux(
        string dmiRoot = "/sys/class/dmi/id",
        string cpuInfoPath = "/proc/cpuinfo",
        string osReleasePath = "/etc/os-release",
        string fanControlParamPath = "/sys/module/thinkpad_acpi/parameters/fan_control",
        string fanProcPath = "/proc/acpi/ibm/fan")
    {
        var machineErrors = new List<string>();
        var envErrors = new List<string>();

        // Read only PII-free hardware/BIOS fields; never read serials, UUIDs, hostname, or username.
        var manufacturer = ReadTrimmed(Path.Combine(dmiRoot, "sys_vendor"));
        var systemFamily = ReadTrimmed(Path.Combine(dmiRoot, "product_family"))
                           ?? ReadTrimmed(Path.Combine(dmiRoot, "product_version"));
        var model = ReadTrimmed(Path.Combine(dmiRoot, "product_name"));
        var sku = ReadTrimmed(Path.Combine(dmiRoot, "product_sku"));
        var baseBoardProduct = ReadTrimmed(Path.Combine(dmiRoot, "board_name"));
        var biosVersion = ReadTrimmed(Path.Combine(dmiRoot, "bios_version"));
        var biosDate = ReadTrimmed(Path.Combine(dmiRoot, "bios_date"));
        var ecFw = ReadTrimmed(Path.Combine(dmiRoot, "ec_firmware_release"));
        var (ecMajor, ecMinor) = ParseEcRelease(ecFw);

        var cpuName = ReadLinuxCpuModel(cpuInfoPath);
        var osPretty = ReadLinuxOsPrettyName(osReleasePath) ?? Environment.OSVersion.VersionString;

        string acpiState;
        if (Directory.Exists("/sys/module/thinkpad_acpi"))
        {
            var fc = ReadTrimmed(fanControlParamPath) ?? "unknown";
            acpiState = File.Exists(fanProcPath)
                ? $"thinkpad_acpi (fan_control={fc})"
                : $"thinkpad_acpi loaded (no /proc/acpi/ibm/fan, fan_control={fc})";
        }
        else
        {
            acpiState = "thinkpad_acpi not loaded";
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
            OsVersion: osPretty,
            OsArchitecture: RuntimeInformation.OSArchitecture.ToString(),
            IsElevated: GetLinuxEffectiveUid() == 0,
            PawnIoServiceState: acpiState,
            PawnIoLibVersion: null,
            Errors: machineErrors);

        var thermalServices = CollectLinuxSystemdServices(envErrors);
        var competing = FindCompetingFanTools(envErrors);
        return (machine, new EnvironmentSnapshot(competing, thermalServices, envErrors));
    }

    private static string? ReadTrimmed(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var s = File.ReadAllText(path).Trim();
            return string.IsNullOrEmpty(s) ? null : s;
        }
        catch { return null; }
    }

    private static (int? Major, int? Minor) ParseEcRelease(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return (null, null);
        var parts = raw.Split('.');
        return parts.Length == 2 && int.TryParse(parts[0], out var maj) && int.TryParse(parts[1], out var min)
            ? (maj, min)
            : (null, null);
    }

    private static string? ReadLinuxCpuModel(string cpuInfoPath)
    {
        try
        {
            if (!File.Exists(cpuInfoPath)) return null;
            foreach (var line in File.ReadLines(cpuInfoPath))
            {
                if (line.StartsWith("model name", StringComparison.OrdinalIgnoreCase))
                {
                    var colon = line.IndexOf(':');
                    if (colon >= 0) return line[(colon + 1)..].Trim();
                }
            }
        }
        catch { }
        return null;
    }

    private static string? ReadLinuxOsPrettyName(string osReleasePath)
    {
        try
        {
            if (!File.Exists(osReleasePath)) return null;
            foreach (var line in File.ReadLines(osReleasePath))
            {
                if (line.StartsWith("PRETTY_NAME=", StringComparison.Ordinal))
                {
                    return line["PRETTY_NAME=".Length..].Trim().Trim('"');
                }
            }
        }
        catch { }
        return null;
    }

    private static IReadOnlyList<ThermalServiceStatus> CollectLinuxSystemdServices(List<string> errors)
    {
        var results = new List<ThermalServiceStatus>();
        try
        {
            foreach (var name in LinuxThermalUnitNames)
            {
                using var proc = Process.Start(new ProcessStartInfo
                {
                    FileName = "systemctl",
                    ArgumentList = { "is-active", name },
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                });
                if (proc is null) continue;
                var state = proc.StandardOutput.ReadToEnd().Trim();
                proc.WaitForExit(1500);
                if (!string.IsNullOrEmpty(state) && !state.Equals("inactive", StringComparison.OrdinalIgnoreCase))
                {
                    results.Add(new ThermalServiceStatus(name, state, null));
                }
            }
        }
        catch (Exception ex)
        {
            errors.Add($"systemctl: {ex.GetType().Name}: {ex.Message}");
        }

        return results;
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
        name.Equals("thinkfan", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("zcfan", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("tpfand", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("nbfc", StringComparison.OrdinalIgnoreCase);

    [SupportedOSPlatform("linux")]
    private static uint GetLinuxEffectiveUid() => geteuid();

    [DllImport("libc", ExactSpelling = true)]
    private static extern uint geteuid();

    [SupportedOSPlatform("windows")]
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

    [SupportedOSPlatform("windows")]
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
