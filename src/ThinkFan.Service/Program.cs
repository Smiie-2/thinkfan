using System.Runtime.Versioning;
using System.Security.Principal;
using Microsoft.Extensions.Hosting.WindowsServices;
using ThinkFan.Service;

if (!OperatingSystem.IsWindows()) return 2;
return await RunWindows();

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
