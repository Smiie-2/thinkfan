using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using ThinkFan.App.Models;
using ThinkFan.App.ViewModels;

namespace ThinkFan.App.Views;

public sealed partial class DashboardPage : Page
{
    private DashboardViewModel? _vm;
    private readonly Border[] _pips = [];
    private double _peakTemp = double.NaN;

    public DashboardPage()
    {
        InitializeComponent();

        _pips = [Pip0, Pip1];

        ModeSelector.ModeChanged += OnModeChanged;
        Loaded += OnPageLoaded;
    }

    public DashboardViewModel? ViewModel => _vm;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        if (e.Parameter is ShellViewModel shell)
        {
            _vm = shell.Dashboard;
            Bindings.Update();

            _vm.SampleAppended += OnSampleAppended;
            _vm.PropertyChanged += OnVmPropertyChanged;
            _vm.ProfilesChanged += OnProfilesChanged;

            Chart.Attach(_vm.History);
            QuickProfileList.ItemsSource = _vm.QuickProfiles;

            ModeSelector.SetModeSilent(_vm.Mode);
            ApplyModeVisuals();
            UpdatePips(_vm.FanLevel);
            UpdateCpuBar(_vm.CpuTempC);
            UpdateBanner();
            UpdateStatusText();
            UpdateActiveProfileLabel();
        }
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        if (_vm is not null)
        {
            _vm.SampleAppended -= OnSampleAppended;
            _vm.PropertyChanged -= OnVmPropertyChanged;
            _vm.ProfilesChanged -= OnProfilesChanged;
        }
    }

    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        Chart.Redraw();
        UpdateCpuBar(_vm?.CpuTempC);
    }

    private void OnSampleAppended(object? sender, EventArgs e)
    {
        if (_vm is null)
        {
            return;
        }

        Chart.Redraw();
        UpdateCpuBar(_vm.CpuTempC);
        UpdatePips(_vm.FanLevel);
        UpdateBanner();
    }

    private async void OnProfilesChanged(object? sender, EventArgs e)
    {
        if (_vm is null)
        {
            return;
        }

        _vm.LoadProfiles(await _vm.Backend.GetProfilesAsync());
    }

    private void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_vm is null)
        {
            return;
        }

        switch (e.PropertyName)
        {
            case nameof(DashboardViewModel.CpuTempC):
                UpdateCpuBar(_vm.CpuTempC);
                break;

            case nameof(DashboardViewModel.FanLevel):
                UpdatePips(_vm.FanLevel);
                break;

            case nameof(DashboardViewModel.Mode):
                ModeSelector.SetModeSilent(_vm.Mode);
                ApplyModeVisuals();
                break;

            case nameof(DashboardViewModel.TelemetryValid):
            case nameof(DashboardViewModel.WritesEnabled):
            case nameof(DashboardViewModel.ServiceNotice):
            case nameof(DashboardViewModel.Owner):
                UpdateBanner();
                ApplyModeVisuals();
                break;

            case nameof(DashboardViewModel.StatusMessage):
                UpdateStatusText();
                break;

            case nameof(DashboardViewModel.ActiveProfileName):
                UpdateActiveProfileLabel();
                break;
        }
    }

    private void UpdateCpuBar(double? tempC)
    {
        if (tempC is not { } temp)
        {
            CpuTempBar.Width = 0;
            return;
        }

        // Bar spans 30..85 °C across the track width (85 is the service hand-back point).
        var fraction = Math.Clamp((temp - 30) / 55.0, 0.02, 1.0);
        var track = CpuBarTrack.ActualWidth;
        if (track > 0)
        {
            CpuTempBar.Width = Math.Max(4, track * fraction);
        }

        if (double.IsNaN(_peakTemp) || temp > _peakTemp)
        {
            _peakTemp = temp;
            CpuPeak.Text = $"{_peakTemp:0.0} °C";
        }

        CpuTempBar.Background = (Brush)Application.Current.Resources[
            temp switch
            {
                >= 80 => "TfHotBrush",
                >= 68 => "TfWarmBrush",
                _ => "TfCoolBrush",
            }];
    }

    private void UpdatePips(int level)
    {
        var activeBrush = (Brush)Application.Current.Resources["TfAccentBrush"];
        var idleBrush = (Brush)Application.Current.Resources["TfCardBackgroundBrush"];
        var filled = level switch
        {
            >= FanLevels.High => 2,
            >= FanLevels.Low => 1,
            _ => 0,
        };

        for (var i = 0; i < _pips.Length; i++)
        {
            _pips[i].Background = i < filled ? activeBrush : idleBrush;
        }
    }

    private void UpdateBanner()
    {
        if (_vm is null)
        {
            return;
        }

        var message = _vm.Backend.ConnectionError;
        LinkBanner.Visibility = message is not null && !_vm.TelemetryValid ? Visibility.Visible : Visibility.Collapsed;
        LinkBannerText.Text = message ?? string.Empty;
    }

    private void UpdateStatusText() => StatusText.Text = _vm?.StatusMessage ?? string.Empty;

    private void UpdateActiveProfileLabel() =>
        ActiveProfileLabel.Text = _vm?.ActiveProfileName is null or "—" ? string.Empty : $"active: {_vm.ActiveProfileName}";

    private void ApplyModeVisuals()
    {
        if (_vm is null)
        {
            return;
        }

        // Manual level buttons are live only in Manual mode with writes enabled; the service
        // only accepts levels 2 and 5.
        var manual = _vm.Mode == ControlMode.Manual && _vm.WritesEnabled;
        ManualLowButton.IsEnabled = manual;
        ManualHighButton.IsEnabled = manual;
        ManualPanel.Opacity = _vm.WritesEnabled ? 1.0 : 0.55;
        ManualWords.Text = _vm.Mode == ControlMode.Manual
            ? $"Manual — {_vm.FanLevelWords}"
            : "Switch to Manual to pick a level.";
    }

    private async void OnModeChanged(object? sender, ControlMode mode)
    {
        if (_vm is null)
        {
            return;
        }

        await _vm.SelectModeCommand.ExecuteAsync(mode.ToString());
        ApplyModeVisuals();
        UpdateBanner();
    }

    private async void OnManualLowClick(object sender, RoutedEventArgs e)
    {
        if (_vm is null)
        {
            return;
        }

        _vm.ManualLevel = FanLevels.Low;
        await _vm.CommitManualLevelCommand.ExecuteAsync(null);
        ApplyModeVisuals();
        UpdateStatusText();
    }

    private async void OnManualHighClick(object sender, RoutedEventArgs e)
    {
        if (_vm is null)
        {
            return;
        }

        _vm.ManualLevel = FanLevels.High;
        await _vm.CommitManualLevelCommand.ExecuteAsync(null);
        ApplyModeVisuals();
        UpdateStatusText();
    }

    private async void OnQuickProfileClick(object sender, RoutedEventArgs e)
    {
        if (_vm is null || sender is not Button { Tag: string id })
        {
            return;
        }

        var profile = _vm.QuickProfiles.FirstOrDefault(p => p.Id == id);
        if (profile is null)
        {
            return;
        }

        await _vm.ActivateQuickProfileCommand.ExecuteAsync(profile);
        UpdateStatusText();
    }
}
