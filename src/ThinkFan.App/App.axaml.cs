using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using ThinkFan.Ipc;

namespace ThinkFan.App;

public partial class App : Application
{
    /// <summary>Set only for the verification harness; null in every normal launch.</summary>
    internal static string? FixtureEndpoint { get; set; }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new MainWindow();
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// A session for the verification harness: the production service unless the harness named a
    /// private pipe/socket owned by the current user.
    /// </summary>
    internal static FanServiceSession? CreateFixtureSession()
    {
        if (FixtureEndpoint is not { } name)
        {
            return null;
        }

        return FanServiceSession.ForTesting(
            () => FanServiceClient.ForFixture(name),
            TimeSpan.FromMilliseconds(400));
    }

    internal static IBrush GetBrush(string key)
    {
        if (Current is { } app &&
            app.TryGetResource(key, app.ActualThemeVariant, out var value) &&
            value is IBrush brush)
        {
            return brush;
        }

        return Brushes.Transparent;
    }
}
