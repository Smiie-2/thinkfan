using Avalonia.Controls;
using Avalonia.Threading;
using ThinkFan.App.Models;
using ThinkFan.App.ViewModels;

namespace ThinkFan.App.Views;

public partial class SettingsView : UserControl, IThinkFanView
{
    private readonly ShellViewModel _shell = null!;

    public SettingsView()
    {
        InitializeComponent();
    }

    public SettingsView(ShellViewModel shell) : this()
    {
        _shell = shell;

        if (OperatingSystem.IsLinux())
        {
            DataSourceCaption.Text =
                "All readings come from ThinkFan.Service over the local Unix socket (/run/thinkfan/thinkfan.sock). There is no simulator in this build and no offline fallback.";
            TargetHardwareText.Text = "ThinkPad E14 Gen 6 · 21M7 · single fan · thinkpad_acpi + EC R2JET48W 1.25";
            AutoStartTitle.Text = "Start on login";
        }

        FailsafeThresholdText.Text = FanSafety.ThresholdLabel;
        FailsafeCaptionText.Text = FanSafety.FullDescription;
        VersionText.Text =
            $"ThinkFan 0.5.1 · live service build · single fan · " +
            $"safety hand-back {FanSafety.ThresholdC:0} °C (not adjustable)";

        _shell.Backend.ConnectionChanged += OnBackendUpdated;
        _shell.Backend.TelemetryUpdated += OnTelemetryUpdated;
        UpdateBackend();
    }

    public void Detach()
    {
        _shell.Backend.ConnectionChanged -= OnBackendUpdated;
        _shell.Backend.TelemetryUpdated -= OnTelemetryUpdated;
    }

    private void OnBackendUpdated(object? sender, EventArgs e) => Dispatcher.UIThread.Post(UpdateBackend);
    private void OnTelemetryUpdated(object? sender, TelemetrySnapshot e) => Dispatcher.UIThread.Post(UpdateBackend);

    private void UpdateBackend()
    {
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
