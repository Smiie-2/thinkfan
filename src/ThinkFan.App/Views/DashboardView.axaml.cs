using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ThinkFan.App.Models;
using ThinkFan.App.ViewModels;

namespace ThinkFan.App.Views;

public partial class DashboardView : UserControl, IThinkFanView
{
    private readonly DashboardViewModel _vm = null!;
    private readonly Border[] _pips = [];
    private readonly (Button Button, int Level)[] _manualButtons = [];
    private double _peakTemp = double.NaN;

    public DashboardView()
    {
        InitializeComponent();
    }

    public DashboardView(ShellViewModel shell) : this()
    {

        _vm = shell.Dashboard;
        DataContext = _vm;

        if (OperatingSystem.IsLinux())
        {
            SubtitleText.Text = "ThinkPad E14 Gen 6 · single fan · thinkpad_acpi";
            CpuRegLabel.Text = "hwmon";
            FanRegLabel.Text = "ibm/fan";
        }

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

    public void Detach()
    {
        _vm.SampleAppended -= OnSampleAppended;
        _vm.PropertyChanged -= OnVmPropertyChanged;
        _vm.ProfilesChanged -= OnProfilesChanged;
        _vm.Backend.ConnectionChanged -= OnBackendConnectionChanged;
    }

    private void OnBackendConnectionChanged(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(() =>
        {
            UpdateBanner();
            ApplyModeVisuals();
        });

    private void OnPageLoaded(object? sender, RoutedEventArgs e)
    {
        Chart.Redraw();
        UpdateCpuBar(_vm.CpuTempC);
        UpdateQuickProfileHighlights();
    }

    private void OnSampleAppended(object? sender, EventArgs e)
    {
        Chart.Redraw();
        UpdateCpuBar(_vm.CpuTempC);
        UpdatePips(_vm.FanLevel);
        UpdateBanner();
    }

    private async void OnProfilesChanged(object? sender, EventArgs e)
    {
        _vm.LoadProfiles(await _vm.Backend.GetProfilesAsync());
        UpdateQuickProfileHighlights();
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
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

        var fraction = Math.Clamp((temp - 30) / 70.0, 0.02, 1.0);
        var track = CpuBarTrack.Bounds.Width;
        if (track > 0)
        {
            CpuTempBar.Width = Math.Max(4, track * fraction);
        }

        if (double.IsNaN(_peakTemp) || temp > _peakTemp)
        {
            _peakTemp = temp;
            CpuPeak.Text = $"{_peakTemp:0.0} °C";
        }

        CpuTempBar.Background = App.GetBrush(temp switch
        {
            >= 90 => "TfHotBrush",
            >= 75 => "TfWarmBrush",
            _ => "TfCoolBrush",
        });
    }

    private void UpdatePips(int level)
    {
        var activeBrush = App.GetBrush(level == FanLevels.Disengaged ? "TfHotBrush" : "TfAccentBrush");
        var idleBrush = App.GetBrush("TfCardBackgroundBrush");
        var filled = !_vm.TelemetryValid || _vm.Owner == ControlOwner.Bios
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
        var message = _vm.Backend.ConnectionError;
        LinkBanner.IsVisible = !string.IsNullOrEmpty(message);
        LinkBannerText.Text = message ?? string.Empty;
    }

    private void UpdateStatusText() => StatusText.Text = _vm.StatusMessage;

    private void UpdateActiveProfileLabel() =>
        ActiveProfileLabel.Text = _vm.ActiveProfileName is null or "—" ? string.Empty : $"active: {_vm.ActiveProfileName}";

    private void UpdateQuickProfileHighlights()
    {
        var activeBg = App.GetBrush("TfAccentSoftBrush");
        var activeStroke = App.GetBrush("TfAccentBrush");
        var idleBg = App.GetBrush("TfCardBackgroundBrush");
        var idleStroke = App.GetBrush("TfCardStrokeBrush");

        foreach (var button in QuickProfileList.GetVisualDescendants().OfType<Button>())
        {
            if (button.Tag is string id)
            {
                var active = string.Equals(id, _vm.ActiveProfileId, StringComparison.OrdinalIgnoreCase);
                button.Background = active ? activeBg : idleBg;
                button.BorderBrush = active ? activeStroke : idleStroke;
            }
        }
    }

    private void ApplyModeVisuals()
    {
        ModeSelector.SetEnabled(_vm.TelemetryValid && _vm.WritesEnabled);

        var manual = _vm.Mode == ControlMode.Manual && _vm.WritesEnabled;
        ManualPanel.Opacity = _vm.WritesEnabled ? 1.0 : 0.55;
        ManualWords.Text = _vm.Mode == ControlMode.Manual
            ? $"Manual — {FanLevels.Describe(_vm.FanLevel)}"
            : "Switch to Manual to pick a level.";

        var activeBg = App.GetBrush("TfAccentSoftBrush");
        var activeStroke = App.GetBrush("TfAccentBrush");
        var idleBg = App.GetBrush("TfCardBackgroundBrush");
        var idleStroke = App.GetBrush("TfCardStrokeBrush");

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
        await _vm.SelectModeCommand.ExecuteAsync(mode.ToString());
        ModeSelector.SetModeSilent(_vm.Mode);
        ApplyModeVisuals();
        UpdateBanner();
    }

    private async void OnManualLevelClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string rawTag } || !int.TryParse(rawTag, out var level))
        {
            return;
        }

        _vm.ManualLevel = level;
        await _vm.CommitManualLevelCommand.ExecuteAsync(null);
        ApplyModeVisuals();
        UpdatePips(_vm.FanLevel);
        UpdateStatusText();
    }

    private async void OnQuickProfileClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id })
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
