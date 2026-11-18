using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using ThinkFan.App.Controls;
using ThinkFan.App.Models;
using ThinkFan.App.ViewModels;

namespace ThinkFan.App.Views;

public sealed partial class DashboardPage : Page
{
    private DashboardViewModel? _vm;
    private readonly Border[] _pips = [];
    private double _peakTemp;

    public DashboardPage()
    {
        InitializeComponent();

        _pips = [Pip0, Pip1, Pip2, Pip3, Pip4, Pip5, Pip6];

        ModeSelector.ModeChanged += OnModeChanged;
        Loaded += OnPageLoaded;
        Unloaded += OnPageUnloaded;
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
            _vm.SeedDemoHistory();

            ModeSelector.SetModeSilent(_vm.Mode);
            ManualSlider.Value = _vm.ManualLevel;
            ApplyModeVisuals(_vm.Mode);
            UpdatePips(_vm.FanLevel);
            UpdateCpuBar(_vm.CpuTempC);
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
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs e)
    {
        // Chart unsubscribes when the page is navigated away from.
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
                ApplyModeVisuals(_vm.Mode);
                break;

            case nameof(DashboardViewModel.ManualLevel):
                ManualLevelValue.Text = $"Level {_vm.ManualLevel}";
                ManualWords.Text = FanLevels.Describe(_vm.ManualLevel);
                break;

            case nameof(DashboardViewModel.StatusMessage):
                StatusText.Text = _vm.StatusMessage;
                break;

            case nameof(DashboardViewModel.ActiveProfileName):
                ActiveProfileLabel.Text = $"active: {_vm.ActiveProfileName}";
                break;
        }
    }

    private void UpdateCpuBar(double tempC)
    {
        // Bar spans 30..100 °C across the track width.
        var fraction = Math.Clamp((tempC - 30) / 70.0, 0.02, 1.0);
        var track = CpuBarTrack.ActualWidth;
        if (track > 0)
        {
            CpuTempBar.Width = Math.Max(4, track * fraction);
        }

        if (tempC > _peakTemp)
        {
            _peakTemp = tempC;
            CpuPeak.Text = $"{_peakTemp:0.0} °C";
        }

        CpuTempBar.Background = (Brush)Application.Current.Resources[
            tempC switch
            {
                >= 85 => "TfHotBrush",
                >= 70 => "TfWarmBrush",
                _ => "TfCoolBrush",
            }];
    }

    private void UpdatePips(int level)
    {
        var activeBrush = (Brush)Application.Current.Resources["TfAccentBrush"];
        var idleBrush = (Brush)Application.Current.Resources["TfCardBackgroundBrush"];

        for (var i = 0; i < _pips.Length; i++)
        {
            _pips[i].Background = i < level ? activeBrush : idleBrush;
        }
    }

    private void ApplyModeVisuals(ControlMode mode)
    {
        var manual = mode == ControlMode.Manual;
        ManualSlider.IsEnabled = manual;
        ManualPanel.Opacity = manual ? 1.0 : 0.55;
        if (manual)
        {
            ManualSlider.Value = _vm?.ManualLevel ?? 2;
        }
    }

    private async void OnModeChanged(object? sender, ControlMode mode)
    {
        if (_vm is null)
        {
            return;
        }

        ApplyModeVisuals(mode);
        await _vm.SelectModeCommand.ExecuteAsync(mode.ToString());
    }

    private async void OnManualSliderChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        var level = (int)Math.Round(e.NewValue);
        ManualLevelValue.Text = $"Level {level}";
        ManualWords.Text = FanLevels.Describe(level);

        if (_vm is null || !ManualSlider.IsEnabled)
        {
            return;
        }

        _vm.ManualLevel = level;
        await _vm.CommitManualLevelCommand.ExecuteAsync(null);
    }

    private async void OnFailsafeToggled(object sender, RoutedEventArgs e)
    {
        if (_vm is null)
        {
            return;
        }

        await _vm.Backend.SetFailsafeArmedAsync(FailsafeToggle.IsOn);
        StatusText.Text = FailsafeToggle.IsOn
            ? "Failsafe armed — the fan will be forced to maximum at 90 °C."
            : "Failsafe disarmed — ThinkFan will not override the curve.";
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
    }
}
