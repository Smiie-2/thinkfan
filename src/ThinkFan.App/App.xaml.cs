using Microsoft.UI.Xaml;
using ThinkFan.Ipc;

namespace ThinkFan.App;

public partial class App : Application
{
    private Window? _window;

    /// <summary>Set only for the packaging verification harness; null in every normal launch.</summary>
    internal static string? FixturePipe { get; set; }

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _window = new MainWindow();
        _window.Activate();
    }

    /// <summary>
    /// A session for the verification harness: the production service unless the harness named a
    /// private pipe owned by the current user. Kept here so the window has no test plumbing.
    /// </summary>
    internal static FanServiceSession? CreateFixtureSession()
    {
        if (FixturePipe is not { } name)
        {
            return null;
        }

        var client = FanServiceClient.ForFixture(name, Program.CurrentUserSid());
        return FanServiceSession.ForTesting(() => client, TimeSpan.FromMilliseconds(400));
    }
}
