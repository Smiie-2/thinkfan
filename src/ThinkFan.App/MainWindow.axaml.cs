using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Media;
using FluentAvalonia.UI.Controls;
using ThinkFan.App.Backends;
using ThinkFan.App.Models;
using ThinkFan.App.Services;
using ThinkFan.App.ViewModels;
using ThinkFan.App.Views;

namespace ThinkFan.App;

public partial class MainWindow : Window
{
    private readonly IUiDispatcher _ui;
    private readonly ShellViewModel _vm;
    private Control? _currentPage;

    public ShellViewModel ViewModel => _vm;

    public MainWindow()
    {
        InitializeComponent();

        if (OperatingSystem.IsWindows())
        {
            TransparencyLevelHint =
            [
                WindowTransparencyLevel.Mica,
                WindowTransparencyLevel.AcrylicBlur,
                WindowTransparencyLevel.None,
            ];
            ExtendClientAreaToDecorationsHint = true;
            ExtendClientAreaTitleBarHeightHint = 34;
            AppTitleBar.IsVisible = true;
        }

        _ui = new AvaloniaUiDispatcher();
        var session = App.CreateFixtureSession();
        IFanBackend backend = session is null ? new ServiceFanBackend() : new ServiceFanBackend(session);
        _vm = new ShellViewModel(backend, _ui);
        RootGrid.DataContext = _vm;

        _vm.Dashboard.PropertyChanged += OnDashboardPropertyChanged;
        _vm.Profiles.ProfilesChanged += async (_, _) => await RefreshQuickProfilesAsync();
        _vm.Backend.ConnectionChanged += (_, _) => _ui.Post(UpdateBackendBadge);
        Closing += OnWindowClosing;

        NavigateTo("dashboard");
        _ = InitializeAsync();
    }

    private void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        try
        {
            _vm.Backend.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        catch
        {
            // Best-effort IPC teardown on exit so the service triggers immediate BIOS hand-back.
        }
    }

    private async Task InitializeAsync()
    {
        UpdateBackendBadge();
        await _vm.InitializeAsync();
        _vm.Dashboard.LoadProfiles(await _vm.Backend.GetProfilesAsync());
        UpdateStatePill();
        UpdateBackendBadge();
    }

    private async Task RefreshQuickProfilesAsync()
    {
        _vm.Dashboard.LoadProfiles(await _vm.Backend.GetProfilesAsync());
    }

    private void OnDashboardPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DashboardViewModel.Owner) or nameof(DashboardViewModel.OwnerText)
            or nameof(DashboardViewModel.TelemetryValid))
        {
            _ui.Post(UpdateStatePill);
        }
    }

    private void UpdateBackendBadge()
    {
        var connected = _vm.Backend.IsConnected;
        BackendBadgeText.Text = connected ? "SERVICE OK" : "NO SERVICE";
        BackendDot.Fill = App.GetBrush(connected ? "TfCoolBrush" : "TfHotBrush");
        ToolTip.SetTip(BackendBadgeText, _vm.Backend.ConnectionError ??
            (connected ? "ThinkFan service connected" : "ThinkFan service not connected"));
    }

    private void UpdateStatePill()
    {
        var owner = _vm.Dashboard.Owner;
        StateText.Text = _vm.Dashboard.OwnerText;

        var fill = App.GetBrush(owner switch
        {
            ControlOwner.Bios => "TfPillBiosBrush",
            ControlOwner.ThinkFan => "TfCoolBrush",
            ControlOwner.Failsafe => "TfHotBrush",
            ControlOwner.External => "TfWarmBrush",
            _ => "TfTextTertiaryBrush",
        });

        var bg = App.GetBrush(owner switch
        {
            ControlOwner.Bios => "TfPillBiosBgBrush",
            ControlOwner.ThinkFan => "TfPillAppBgBrush",
            ControlOwner.Failsafe => "TfPillFailsafeBgBrush",
            ControlOwner.External => "TfPillFailsafeBgBrush",
            _ => "TfCardBackgroundBrush",
        });

        StateDot.Fill = fill;
        StatePill.Background = bg;
        StatePill.BorderBrush = fill;
    }

    private void Nav_SelectionChanged(object? sender, FANavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is not FANavigationViewItem item)
        {
            return;
        }

        var tag = item.Tag as string ?? "dashboard";
        SectionLabel.Text = item.Content as string ?? "Dashboard";
        NavigateTo(tag);
    }

    private void NavigateTo(string tag)
    {
        if (_currentPage is IThinkFanView previous)
        {
            previous.Detach();
        }

        Control next = tag switch
        {
            "curves" => new CurvesView(_vm),
            "profiles" => new ProfilesView(_vm),
            "automation" => new AutomationView(),
            "logs" => new LogsView(),
            "settings" => new SettingsView(_vm),
            _ => new DashboardView(_vm),
        };

        _currentPage = next;
        PageHost.Content = next;
    }
}

internal interface IThinkFanView
{
    void Detach();
}
