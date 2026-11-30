using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using ThinkFan.App.Models;
using ThinkFan.App.ViewModels;

namespace ThinkFan.App.Views;

public sealed partial class CurvesPage : Page
{
    private CurvesViewModel? _vm;
    private bool _syncingSlider;

    public CurvesPage()
    {
        InitializeComponent();
        Editor.ShowCurrentMarker = false;
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        if (e.Parameter is not ShellViewModel shell)
        {
            return;
        }

        _vm = shell.Curves;
        await _vm.RefreshAsync();
        _vm.SyncToActiveProfile(shell.Dashboard.ActiveProfileId);

        Editor.LevelLocked = true;
        Editor.MinStepTempC = _vm.MinThresholdC;
        Editor.MaxStepTempC = _vm.MaxThresholdC;

        ProfileCombo.ItemsSource = _vm.Profiles;
        ProfileCombo.SelectedItem = _vm.SelectedProfile;
        PointList.ItemsSource = _vm.Points;

        Editor.PointsChanged += OnEditorPointsChanged;
        _vm.LiveUpdated += OnLiveUpdated;
        _vm.PropertyChanged += OnVmPropertyChanged;

        HintText.Text = _vm.Hint;
        SyncSliderFromVm();
        LoadEditorPoints();
        UpdateLive();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        if (_vm is not null)
        {
            Editor.PointsChanged -= OnEditorPointsChanged;
            _vm.LiveUpdated -= OnLiveUpdated;
            _vm.PropertyChanged -= OnVmPropertyChanged;
        }
    }

    private void LoadEditorPoints()
    {
        if (_vm is null)
        {
            return;
        }

        Editor.SetPoints(_vm.Points.Select(p => p.Clone()));
        Editor.FailsafeTempC = _vm.FailsafeTempC;
        Editor.Redraw();
        ThresholdValue.Text = $"{_vm.ThresholdC}";
        PointsSummary.Text = _vm.PointsSummary;
        UpdateDirtyBadge();
    }

    private void SyncSliderFromVm()
    {
        if (_vm is null)
        {
            return;
        }

        _syncingSlider = true;
        ThresholdSlider.Value = _vm.ThresholdC;
        _syncingSlider = false;
    }

    private void OnThresholdSliderChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_syncingSlider || _vm is null)
        {
            return;
        }

        _vm.SetThresholdFromCanvas(e.NewValue);
        LoadEditorPoints();
    }

    private void OnEditorPointsChanged(object? sender, IReadOnlyList<CurvePoint> points)
    {
        if (_vm is null)
        {
            return;
        }

        // The editor in locked mode only moves the step temperature.
        var step = points.FirstOrDefault(p => p.Level == FanLevels.High);
        if (step is not null)
        {
            _vm.SetThresholdFromCanvas(step.TempC);
        }

        SyncSliderFromVm();
        LoadEditorPoints();
    }

    private void OnLiveUpdated(object? sender, EventArgs e) => UpdateLive();

    private void UpdateLive()
    {
        if (_vm is null)
        {
            return;
        }

        LiveTemp.Text = _vm.CurrentTempC is { } c ? $"{c:0}" : "—";
        ActualLevel.Text = _vm.CurrentLevel is 2 or 5 ? $"Level {_vm.CurrentLevel}" : "—";

        var high = _vm.Points.FirstOrDefault(p => p.Level == FanLevels.High);
        if (_vm.CurrentTempC is { } t)
        {
            CurveLevel.Text = $"Level {(high is not null && t >= high.TempC ? FanLevels.High : FanLevels.Low)}";
            Editor.CurrentTempC = t;
            Editor.ShowCurrentMarker = true;
        }
        else
        {
            CurveLevel.Text = "—";
            Editor.ShowCurrentMarker = false;
        }

        Editor.Redraw();
    }

    private void UpdateDirtyBadge() =>
        DirtyBadge.Visibility = _vm?.IsDirty == true ? Visibility.Visible : Visibility.Collapsed;

    private void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_vm is null)
        {
            return;
        }

        switch (e.PropertyName)
        {
            case nameof(CurvesViewModel.IsDirty):
                UpdateDirtyBadge();
                break;

            case nameof(CurvesViewModel.Hint):
                HintText.Text = _vm.Hint;
                break;

            case nameof(CurvesViewModel.PointsSummary):
                PointsSummary.Text = _vm.PointsSummary;
                break;

            case nameof(CurvesViewModel.SelectedProfile):
                ProfileCombo.SelectedItem = _vm.SelectedProfile;
                break;

            case nameof(CurvesViewModel.ThresholdC):
                ThresholdValue.Text = $"{_vm.ThresholdC}";
                SyncSliderFromVm();
                break;
        }
    }

    private void OnProfileComboChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_vm is null || ProfileCombo.SelectedItem is not FanProfile profile)
        {
            return;
        }

        if (!ReferenceEquals(_vm.SelectedProfile, profile))
        {
            _vm.SelectedProfile = profile;
            SyncSliderFromVm();
            LoadEditorPoints();
            UpdateLive();
        }
    }

    private async void OnSave(object sender, RoutedEventArgs e)
    {
        if (_vm is null)
        {
            return;
        }

        await _vm.SaveCurveCommand.ExecuteAsync(null);
        HintText.Text = _vm.Hint;
        UpdateDirtyBadge();
    }

    private void OnRevert(object sender, RoutedEventArgs e)
    {
        if (_vm is null)
        {
            return;
        }

        _vm.RevertCurveCommand.Execute(null);
        SyncSliderFromVm();
        LoadEditorPoints();
        HintText.Text = _vm.Hint;
    }

    private async void OnReset(object sender, RoutedEventArgs e)
    {
        if (_vm is null)
        {
            return;
        }

        await _vm.ResetCurveCommand.ExecuteAsync(null);
        SyncSliderFromVm();
        LoadEditorPoints();
        HintText.Text = _vm.Hint;
    }
}
