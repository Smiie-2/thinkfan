using System.Management;
using System.Runtime.Versioning;
using System.Security.Principal;
using Microsoft.Extensions.Hosting.WindowsServices;
using ThinkFan.Ipc;
using ThinkFan.Service;

if (OperatingSystem.IsWindows())
{
    if (args.Length >= 2 && args[0] == "--configure-install")
    {
        return ConfigureInstallWindows(args);
    }

    return await RunWindows();
}

if (OperatingSystem.IsLinux())
{
    if (args.Length >= 2 && args[0] == "--configure-install")
    {
        return ConfigureInstallLinux(args);
    }

    return await RunLinux();
}

Console.Error.WriteLine("ThinkFan.Service supports Windows and Linux only.");
return 2;

[SupportedOSPlatform("windows")]
static int ConfigureInstallWindows(string[] args)
{
    if (WindowsServiceHelpers.IsWindowsService())
    {
        return 2;
    }

    using var identity = WindowsIdentity.GetCurrent();
    var principal = new WindowsPrincipal(identity);
    if (!principal.IsInRole(WindowsBuiltInRole.Administrator))
    {
        Console.Error.WriteLine("--configure-install requires administrator elevation.");
        return 2;
    }

    try
    {
        TargetIdentity.RequireMatch(ReadWmi("Win32_ComputerSystem", "Model"), ReadWmi("Win32_BIOS", "SMBIOSBIOSVersion"));
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "ThinkFan");
        if (!Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory).Equals(root, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("ThinkFan must be installed in Program Files\\ThinkFan.");
        }

        var pawnIoDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PawnIO");
        var mode = args[1];
        var clientAccount = args.Length >= 3 ? args[2] : null;
        InstallConfigurator.Configure(root, pawnIoDir, mode, clientAccount);
        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"Install configuration failed: {ex.Message}");
        return 1;
    }
}

[SupportedOSPlatform("windows")]
static string? ReadWmi(string table, string property)
{
    using var search = new ManagementObjectSearcher($"SELECT {property} FROM {table}");
    using var rows = search.Get();
    var instances = rows.Cast<ManagementObject>().ToArray();
    try { return instances.Length == 1 ? instances[0][property]?.ToString() : null; }
    finally { foreach (var row in instances) row.Dispose(); }
}

[SupportedOSPlatform("windows")]
static async Task<int> RunWindows()
{
    if (!WindowsServiceHelpers.IsWindowsService() || !WindowsIdentity.GetCurrent().IsSystem)
    {
        Console.Error.WriteLine("ThinkFan.Service only runs as a LocalSystem Windows service; use the installer on the supported laptop.");
        return 2;
    }

    var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
    {
        DisableDefaults = true, ContentRootPath = AppContext.BaseDirectory,
    });
    builder.Services.AddWindowsService(o => o.ServiceName = "ThinkFan");
    builder.Services.AddHostedService<HardwareWorker>();
    await builder.Build().RunAsync();
    return Environment.ExitCode;
}

[SupportedOSPlatform("linux")]
static int ConfigureInstallLinux(string[] args)
{
    if (UnixPeerCredentials.GetCurrentUid() != 0)
    {
        Console.Error.WriteLine("--configure-install requires root privileges.");
        return 2;
    }

    try
    {
        var (model, bios) = LinuxDmiReader.Read();
        TargetIdentity.RequireMatch(model, bios);

        var mode = args[1];
        string? clientUser = null;
        var writeModprobe = false;

        for (var i = 2; i < args.Length; i++)
        {
            if (args[i] == "--write-modprobe")
            {
                writeModprobe = true;
            }
            else if (clientUser is null)
            {
                clientUser = args[i];
            }
            else
            {
                throw new ArgumentException($"Unexpected argument: {args[i]}");
            }
        }

        LinuxInstallConfigurator.Configure(
            LinuxInstallConfigurator.DefaultConfigDir,
            mode,
            clientUser,
            writeModprobe: writeModprobe);
        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"Install configuration failed: {ex.Message}");
        return 1;
    }
}

[SupportedOSPlatform("linux")]
static async Task<int> RunLinux()
{
    if (UnixPeerCredentials.GetCurrentUid() != 0)
    {
        Console.Error.WriteLine("ThinkFan.Service must run as root via systemd.");
        return 2;
    }

    var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
    {
        DisableDefaults = true, ContentRootPath = AppContext.BaseDirectory,
    });
    builder.Services.AddSystemd();
    builder.Services.AddHostedService<LinuxHardwareWorker>();
    await builder.Build().RunAsync();
    return Environment.ExitCode;
}
