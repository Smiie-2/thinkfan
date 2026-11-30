using System.ComponentModel;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using ThinkFan.App.Backends;
using ThinkFan.App.Services;
using ThinkFan.App.ViewModels;
using Windows.Graphics;
using WinRT.Interop;

namespace ThinkFan.App;

public sealed partial class MainWindow : Window
{
    private readonly DispatcherQueue _dispatcher;
    private ShellViewModel? _vm;

    public ShellViewModel? ViewModel => _vm;

    public MainWindow()
    {
        InitializeComponent();

        Title = "ThinkFan";
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        SystemBackdrop = new MicaBackdrop { Kind = MicaKind.BaseAlt };

        _dispatcher = DispatcherQueue.GetForCurrentThread();

        TryResizeAndCenter(1180, 820);

        // Real service backend; the UI never falls back to a simulator. The only alternative is
        // the packaging verification harness pointing at a private fixture pipe.
        var ui = new DispatcherQueueUiDispatcher(_dispatcher);
        var session = App.CreateFixtureSession();
        IFanBackend backend = session is null ? new ServiceFanBackend() : new ServiceFanBackend(session);
        _vm = new ShellViewModel(backend, ui);
        RootGrid.DataContext = _vm;

        _vm.Dashboard.PropertyChanged += OnDashboardPropertyChanged;
        _vm.Profiles.ProfilesChanged += async (_, _) => await RefreshQuickProfilesAsync();
        _vm.Backend.ConnectionChanged += (_, _) => _dispatcher.TryEnqueue(UpdateBackendBadge);
        Closed += OnWindowClosed;

        ContentFrame.Navigate(typeof(Views.DashboardPage), _vm);

        _ = InitializeAsync();
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        if (_vm is null)
        {
            return;
        }

        try
        {
            _vm.Backend.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        catch
        {
            // Best-effort pipe teardown on exit so the service triggers immediate BIOS hand-back.
        }
    }

    private async Task InitializeAsync()
    {
        if (_vm is null)
        {
            return;
        }

        UpdateBackendBadge();
        await _vm.InitializeAsync();
        _vm.Dashboard.LoadProfiles(await _vm.Backend.GetProfilesAsync());
        UpdateStatePill();
        UpdateBackendBadge();
    }

    private async Task RefreshQuickProfilesAsync()
    {
        if (_vm is null)
        {
            return;
        }

        _vm.Dashboard.LoadProfiles(await _vm.Backend.GetProfilesAsync());
    }

    private void TryResizeAndCenter(int width, int height)
    {
        try
        {
            var hwnd = WindowNative.GetWindowHandle(this);
            var id = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(hwnd);
            var appWindow = AppWindow.GetFromWindowId(id);

            var work = DisplayArea.GetFromWindowId(id, DisplayAreaFallback.Primary).WorkArea;
            var w = Math.Min(width, work.Width - 80);
            var h = Math.Min(height, work.Height - 80);
            var x = work.X + ((work.Width - w) / 2);
            var y = work.Y + ((work.Height - h) / 2);

            appWindow.MoveAndResize(new RectInt32(x, y, w, h));
        }
        catch
        {
            // Non-fatal: the window simply keeps its default size.
        }
    }

    private void OnDashboardPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DashboardViewModel.Owner) or nameof(DashboardViewModel.OwnerText)
            or nameof(DashboardViewModel.TelemetryValid))
        {
            if (_dispatcher.HasThreadAccess)
            {
                UpdateStatePill();
            }
            else
            {
                _dispatcher.TryEnqueue(UpdateStatePill);
            }
        }
    }

    private void UpdateBackendBadge()
    {
        if (_vm is null)
        {
            return;
        }

        var connected = _vm.Backend.IsConnected;
        BackendBadgeText.Text = connected ? "SERVICE OK" : "NO SERVICE";
        BackendDot.Fill = (Brush)Application.Current.Resources[connected ? "TfCoolBrush" : "TfHotBrush"];
        ToolTipService.SetToolTip(BackendBadgeText, _vm.Backend.ConnectionError ??
            (connected ? "ThinkFan service connected" : "ThinkFan service not connected"));
    }

    private void UpdateStatePill()
    {
        if (_vm is null)
        {
            return;
        }

        var owner = _vm.Dashboard.Owner;
        StateText.Text = _vm.Dashboard.OwnerText;

        var fill = (Brush)Application.Current.Resources[
            owner switch
            {
                Models.ControlOwner.Bios => "TfPillBiosBrush",
                Models.ControlOwner.ThinkFan => "TfCoolBrush",
                Models.ControlOwner.Failsafe => "TfHotBrush",
                Models.ControlOwner.External => "TfWarmBrush",
                _ => "TfTextTertiaryBrush",
            }];

        var bg = (Brush)Application.Current.Resources[
            owner switch
            {
                Models.ControlOwner.Bios => "TfPillBiosBgBrush",
                Models.ControlOwner.ThinkFan => "TfPillAppBgBrush",
                Models.ControlOwner.Failsafe => "TfPillFailsafeBgBrush",
                Models.ControlOwner.External => "TfPillFailsafeBgBrush",
                _ => "TfCardBackgroundBrush",
            }];

        StateDot.Fill = fill;
        StatePill.Background = bg;
        StatePill.BorderBrush = fill;
    }

    private void Nav_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (_vm is null || args.SelectedItem is not NavigationViewItem item)
        {
            return;
        }

        var tag = item.Tag as string ?? "dashboard";
        SectionLabel.Text = item.Content as string ?? "Dashboard";

        Type page = tag switch
        {
            "curves" => typeof(Views.CurvesPage),
            "profiles" => typeof(Views.ProfilesPage),
            "automation" => typeof(Views.AutomationPage),
            "logs" => typeof(Views.LogsPage),
            "settings" => typeof(Views.SettingsPage),
            _ => typeof(Views.DashboardPage),
        };

        if (ContentFrame.CurrentSourcePageType != page)
        {
            ContentFrame.Navigate(page, _vm);
        }
    }
}
