using Avalonia;
using ThinkFan.Ipc;

namespace ThinkFan.App;

/// <summary>
/// Entry point. The normal path is the Avalonia dashboard against the installed ThinkFan service.
/// <list type="bullet">
/// <item><c>--check</c> connects once, confirms a valid thermal sample with BIOS ownership and exits
/// with 0/2/3 — used by both Windows and Linux installers.</item>
/// <item><c>--fixture-pipe NAME</c> (or <c>--fixture-socket NAME</c>) is the verification harness:
/// it points the real UI binary at a private pipe/socket backed by a simulated EC/ACPI backend.</item>
/// </list>
/// </summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        string? fixtureEndpoint = null;
        var checkOnly = false;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--check":
                    checkOnly = true;
                    break;
                case "--fixture-pipe":
                case "--fixture-socket":
                    if (i + 1 >= args.Length || !IsSafeEndpointName(args[i + 1]))
                    {
                        return 1;
                    }

                    fixtureEndpoint = args[++i];
                    break;
                default:
                    return 1;
            }
        }

        if (checkOnly)
        {
            return Check(fixtureEndpoint);
        }

        App.FixtureEndpoint = fixtureEndpoint;
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();

    /// <summary>Exit codes: 0 valid telemetry with BIOS ownership, 2 cannot reach the service, 3 reached it but not ready.</summary>
    private static int Check(string? fixtureEndpoint)
    {
        try
        {
            StatusMessage status;
            if (fixtureEndpoint is null)
            {
                status = FanServiceSession.Check();
            }
            else
            {
                using var client = FanServiceClient.ForFixture(fixtureEndpoint);
                status = client.ConnectAsync().GetAwaiter().GetResult();
            }

            return status is { TelemetryValid: true, FanController: "bios", FanLevel: 128 } ? 0 : 3;
        }
        catch
        {
            return 2;
        }
    }

    private static bool IsSafeEndpointName(string name) =>
        name.Length is > 4 and <= 64 &&
        name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
}
