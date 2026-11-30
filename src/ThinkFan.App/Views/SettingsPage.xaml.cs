using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using ThinkFan.App.Models;
using ThinkFan.App.ViewModels;

namespace ThinkFan.App.Views;

public sealed partial class SettingsPage : Page
{
    private ShellViewModel? _shell;

    public SettingsPage()
    {
        InitializeComponent();

        // Static copy comes from the shared safety model so it cannot drift from the service.
        FailsafeThresholdText.Text = FanSafety.ThresholdLabel;
        FailsafeCaptionText.Text = FanSafety.FullDescription;
        VersionText.Text =
            $"ThinkFan 0.4.0 · live service build · single fan · " +
            $"safety hand-back {FanSafety.ThresholdC:0} °C (not adjustable)";
    }

    public DashboardViewModel? ViewModel { get; private set; }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        if (e.Parameter is ShellViewModel shell)
        {
            _shell = shell;
            ViewModel = shell.Dashboard;
            shell.Backend.ConnectionChanged += OnBackendUpdated;
            shell.Backend.TelemetryUpdated += OnTelemetryUpdated;
            UpdateBackend();
        }
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        if (_shell is not null)
        {
            _shell.Backend.ConnectionChanged -= OnBackendUpdated;
            _shell.Backend.TelemetryUpdated -= OnTelemetryUpdated;
        }
    }

    private void OnBackendUpdated(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(UpdateBackend);

    private void OnTelemetryUpdated(object? sender, TelemetrySnapshot e) => DispatcherQueue.TryEnqueue(UpdateBackend);

    private void UpdateBackend()
    {
        if (_shell is null)
        {
            return;
        }

        var backend = _shell.Backend;
        BackendStateText.Text = backend.IsConnected ? "Connected" : "Disconnected";
        BackendDetailText.Text = backend.IsConnected
            ? "Live telemetry from the local ThinkFan service"
            : backend.ConnectionError ?? "The ThinkFan service is not connected.";

        WritesText.Text = backend.IsConnected
            ? backend.Latest?.WritesEnabled switch
            {
                true => "Enabled",
                false => "Read-only",
                null => "Unknown",
            }
            : "Unknown";
    }
}
