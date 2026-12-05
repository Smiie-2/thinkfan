using System.Runtime.Versioning;
using System.Security.Principal;

namespace ThinkFan.Ipc;

internal static class LocalIpcDefaults
{
    public static ILocalIpcClient CreateDefaultClient()
    {
        if (OperatingSystem.IsWindows())
        {
            return new WindowsPipeIpcClient(LocalServicePipe.CreateClient, LocalServicePipe.IsSystemOwned);
        }

        if (OperatingSystem.IsLinux())
        {
            return new UnixSocketIpcClient(UnixSocketIpcTransport.DefaultSocketPath, expectedServerUid: 0);
        }

        throw new PlatformNotSupportedException("ThinkFan local IPC is supported on Windows and Linux only.");
    }

    public static ILocalIpcClient CreateFixtureClient(string endpointName)
    {
        if (OperatingSystem.IsWindows())
        {
            return CreateWindowsFixtureClient(endpointName);
        }

        if (OperatingSystem.IsLinux())
        {
            return CreateLinuxFixtureClient(endpointName);
        }

        throw new PlatformNotSupportedException("ThinkFan local IPC is supported on Windows and Linux only.");
    }

    [SupportedOSPlatform("windows")]
    private static ILocalIpcClient CreateWindowsFixtureClient(string endpointName)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var expectedSid = identity.User?.Value
            ?? throw new InvalidOperationException("Could not determine current Windows SID.");
        return new WindowsPipeIpcClient(
            () => LocalServicePipe.CreateClientFor(endpointName),
            pipe => LocalServicePipe.OwnerOf(pipe)?.Value == expectedSid);
    }

    [SupportedOSPlatform("linux")]
    private static ILocalIpcClient CreateLinuxFixtureClient(string endpointName)
    {
        var socketPath = endpointName.StartsWith('/')
            ? endpointName
            : UnixSocketIpcTransport.FixtureSocketPath(endpointName);
        return new UnixSocketIpcClient(socketPath, UnixPeerCredentials.GetCurrentUid());
    }
}
