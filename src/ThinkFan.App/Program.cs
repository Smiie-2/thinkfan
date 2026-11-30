using System.Security.Principal;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using ThinkFan.Ipc;

namespace ThinkFan.App;

/// <summary>
/// Entry point. The normal path is the WinUI dashboard against the installed ThinkFan service.
/// <list type="bullet">
/// <item><c>--check</c> connects once, confirms a valid thermal sample with BIOS ownership and exits
/// with 0/2/3 — used by Install.ps1.</item>
/// <item><c>--fixture-pipe NAME</c> is the packaging verification harness: it points the real UI
/// binary at a private named pipe backed by a simulated EC, so the packaged app can be exercised
/// end-to-end with no hardware and no production service. The pipe owner must be the current user or
/// SYSTEM; anything else is refused before the window opens.</item>
/// </list>
/// </summary>
public static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--check"])
        {
            return Check();
        }

        string? fixturePipe = null;
        if (args.Length > 0)
        {
            if (args is ["--fixture-pipe", var name] && IsSafePipeName(name))
            {
                fixturePipe = name;
            }
            else
            {
                return 1;
            }
        }

        App.FixturePipe = fixturePipe;
        global::WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(_ =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            var app = new App();
            GC.KeepAlive(app);
        });
        return 0;
    }

    /// <summary>Exit codes: 0 valid telemetry with BIOS ownership, 2 cannot reach the service, 3 reached it but not ready.</summary>
    private static int Check()
    {
        try
        {
            var status = FanServiceSession.Check();
            return status is { TelemetryValid: true, FanController: "bios", FanLevel: 128 } ? 0 : 3;
        }
        catch
        {
            return 2;
        }
    }

    private static bool IsSafePipeName(string name) =>
        name.Length is > 4 and <= 64 &&
        name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    /// <summary>Owner SID the fixture client must match (the current user).</summary>
    internal static SecurityIdentifier CurrentUserSid()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return identity.User!;
    }
}
