using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using ThinkFan.App.Models;
using ThinkFan.App.ViewModels;

namespace ThinkFan.App.Views;

public sealed partial class SettingsPage : Page
{
    public SettingsPage()
    {
        InitializeComponent();

        // Static copy comes from the shared safety model so it cannot drift from the simulator.
        FailsafeThresholdText.Text = FanSafety.ThresholdLabel;
        FailsafeCaptionText.Text = FanSafety.FullDescription;
        VersionText.Text =
            $"ThinkFan 0.2.0 · phase 2 (UI against simulator) · single fan · " +
            $"failsafe {FanSafety.ThresholdC:0} °C / release {FanSafety.ReleaseC:0} °C";
    }

    public DashboardViewModel? ViewModel { get; private set; }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        if (e.Parameter is ShellViewModel shell)
        {
            ViewModel = shell.Dashboard;
        }
    }
}
