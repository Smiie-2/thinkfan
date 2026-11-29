using ThinkFan.Ipc;

namespace ThinkFan.Desktop;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--check"])
        {
            try
            {
                using var client = new FanServiceClient();
                var status = client.ConnectAsync().GetAwaiter().GetResult();
                return status is { TelemetryValid: true, FanController: "bios", FanLevel: 128 } ? 0 : 3;
            }
            catch { return 2; }
        }
        if (args.Length != 0) return 1;
        ApplicationConfiguration.Initialize();
        Application.Run(new FanWindow());
        return 0;
    }
}
