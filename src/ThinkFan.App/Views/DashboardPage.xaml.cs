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
    private readonly (Button Button, int Level)[] _manualButtons = [];
    private double _peakTemp = double.NaN;

    public DashboardPage()
    {
        InitializeComponent();

        _pips = [Pip0, Pip1, Pip2, Pip3, Pip4, Pip5, Pip6];
        _manualButtons =
        [
            (ManualBtn0, 0),
            (ManualBtn1, 1),
            (ManualBtn2, 2),
            (ManualBtn3, 3),
            (ManualBtn4, 4),
            (ManualBtn5, 5),
            (ManualBtn6, 6),
            (ManualBtn7, 7),
            (ManualBtnDisengaged, FanLevels.Disengaged),
        ];

        ModeSelector.ModeChanged += OnModeChanged;
        Loaded += OnPageLoaded;
        QuickProfileList.Loaded += (_, _) => UpdateQuickProfileHighlights();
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
            _vm.Backend.ConnectionChanged += OnBackendConnectionChanged;

            Chart.Attach(_vm.History);
            QuickProfileList.ItemsSource = _vm.QuickProfiles;

            ModeSelector.SetModeSilent(_vm.Mode);
            ApplyModeVisuals();
            UpdatePips(_vm.FanLevel);
            UpdateCpuBar(_vm.CpuTempC);
            UpdateBanner();
            UpdateStatusText();
            UpdateActiveProfileLabel();
            UpdateQuickProfileHighlights();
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
            _vm.Backend.ConnectionChanged -= OnBackendConnectionChanged;
        }
    }

    private void OnBackendConnectionChanged(object? sender, EventArgs e) =>
        DispatcherQueue.TryEnqueue(() =>
        {
            UpdateBanner();
            ApplyModeVisuals();
        });

    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        Chart.Redraw();
        UpdateCpuBar(_vm?.CpuTempC);
        UpdateQuickProfileHighlights();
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
        UpdateQuickProfileHighlights();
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
                ApplyModeVisuals();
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
            case nameof(DashboardViewModel.ActiveProfileId):
                UpdateActiveProfileLabel();
                UpdateQuickProfileHighlights();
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

        // Bar spans 30..100 °C across the track width (100 is the emergency hand-back point).
        var fraction = Math.Clamp((temp - 30) / 70.0, 0.02, 1.0);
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
                >= 90 => "TfHotBrush",
                >= 75 => "TfWarmBrush",
                _ => "TfCoolBrush",
            }];
    }

    private void UpdatePips(int level)
    {
        var activeBrush = (Brush)Application.Current.Resources[
            level == FanLevels.Disengaged ? "TfHotBrush" : "TfAccentBrush"];
        var idleBrush = (Brush)Application.Current.Resources["TfCardBackgroundBrush"];
        var filled = _vm?.TelemetryValid != true || _vm.Owner == ControlOwner.Bios
            ? 0
            : level == FanLevels.Disengaged
                ? _pips.Length
                : Math.Clamp(level, 0, _pips.Length);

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
        LinkBanner.Visibility = !string.IsNullOrEmpty(message) ? Visibility.Visible : Visibility.Collapsed;
        LinkBannerText.Text = message ?? string.Empty;
    }

    private void UpdateStatusText() => StatusText.Text = _vm?.StatusMessage ?? string.Empty;

    private void UpdateActiveProfileLabel() =>
        ActiveProfileLabel.Text = _vm?.ActiveProfileName is null or "—" ? string.Empty : $"active: {_vm.ActiveProfileName}";

    private void UpdateQuickProfileHighlights()
    {
        if (_vm is null || QuickProfileList.ItemsPanelRoot is not Panel panel)
        {
            return;
        }

        var activeBg = (Brush)Application.Current.Resources["TfAccentSoftBrush"];
        var activeStroke = (Brush)Application.Current.Resources["TfAccentBrush"];
        var idleBg = (Brush)Application.Current.Resources["TfCardBackgroundBrush"];
        var idleStroke = (Brush)Application.Current.Resources["TfCardStrokeBrush"];

        foreach (var child in panel.Children)
        {
            if (VisualTreeHelper.GetChildrenCount(child) > 0 &&
                VisualTreeHelper.GetChild(child, 0) is Button { Tag: string id } button)
            {
                var active = string.Equals(id, _vm.ActiveProfileId, StringComparison.OrdinalIgnoreCase);
                button.Background = active ? activeBg : idleBg;
                button.BorderBrush = active ? activeStroke : idleStroke;
            }
        }
    }

    private void ApplyModeVisuals()
    {
        if (_vm is null)
        {
            return;
        }

        ModeSelector.SetEnabled(_vm.TelemetryValid && _vm.WritesEnabled);

        var manual = _vm.Mode == ControlMode.Manual && _vm.WritesEnabled;
        ManualPanel.Opacity = _vm.WritesEnabled ? 1.0 : 0.55;
        ManualWords.Text = _vm.Mode == ControlMode.Manual
            ? $"Manual — {FanLevels.Describe(_vm.FanLevel)}"
            : "Switch to Manual to pick a level.";

        var activeBg = (Brush)Application.Current.Resources["TfAccentSoftBrush"];
        var activeStroke = (Brush)Application.Current.Resources["TfAccentBrush"];
        var idleBg = (Brush)Application.Current.Resources["TfCardBackgroundBrush"];
        var idleStroke = (Brush)Application.Current.Resources["TfCardStrokeBrush"];

        foreach (var (button, level) in _manualButtons)
        {
            button.IsEnabled = manual;
            var isSelected = manual && _vm.FanLevel == level;
            button.Background = isSelected ? activeBg : idleBg;
            button.BorderBrush = isSelected ? activeStroke : idleStroke;
        }
    }

    private async void OnModeChanged(object? sender, ControlMode mode)
    {
        if (_vm is null)
        {
            return;
        }

        await _vm.SelectModeCommand.ExecuteAsync(mode.ToString());
        ModeSelector.SetModeSilent(_vm.Mode);
        ApplyModeVisuals();
        UpdateBanner();
    }

    private async void OnManualLevelClick(object sender, RoutedEventArgs e)
    {
        if (_vm is null || sender is not Button { Tag: string rawTag } || !int.TryParse(rawTag, out var level))
        {
            return;
        }

        _vm.ManualLevel = level;
        await _vm.CommitManualLevelCommand.ExecuteAsync(null);
        ApplyModeVisuals();
        UpdatePips(_vm.FanLevel);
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
