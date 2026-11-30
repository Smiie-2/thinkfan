using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using ThinkFan.App.Models;
using ThinkFan.App.ViewModels;

namespace ThinkFan.App.Views;

public sealed partial class CurvesPage : Page
{
    private CurvesViewModel? _vm;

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

        ProfileCombo.ItemsSource = _vm.Profiles;
        ProfileCombo.SelectedItem = _vm.SelectedProfile;
        PointList.ItemsSource = _vm.Points;

        Editor.PointsChanged += OnEditorPointsChanged;
        Editor.SelectionChanged += OnEditorSelectionChanged;
        Editor.PointDragging += OnEditorPointDragging;
        _vm.LiveUpdated += OnLiveUpdated;
        _vm.PropertyChanged += OnVmPropertyChanged;

        HintText.Text = _vm.Hint;
        LoadEditorPoints();
        UpdateSelectedPointBar();
        UpdateLive();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        if (_vm is not null)
        {
            Editor.PointsChanged -= OnEditorPointsChanged;
            Editor.SelectionChanged -= OnEditorSelectionChanged;
            Editor.PointDragging -= OnEditorPointDragging;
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

        var selectedIdx = _vm.SelectedPoint is { } sel ? _vm.Points.IndexOf(sel) : 0;
        Editor.FailsafeTempC = _vm.FailsafeTempC;
        Editor.SetPoints(_vm.Points, selectedIdx);
        HysteresisText.Text = _vm.HysteresisLabel;
        PointsSummary.Text = _vm.PointsSummary;
        UpdateDirtyBadge();
        UpdateSelectedPointBar();
    }

    private void UpdateSelectedPointBar()
    {
        if (_vm is null)
        {
            return;
        }

        SelectedTempText.Text = _vm.SelectedTempLabel;
        SelectedPercentText.Text = _vm.SelectedPercentLabel;
        SelectedEcText.Text = _vm.SelectedTranslatedLabel;

        var hasSel = _vm.HasSelectedPoint;
        PointTempMinusBtn.IsEnabled = hasSel;
        PointTempPlusBtn.IsEnabled = hasSel;
        PointPercentMinusBtn.IsEnabled = hasSel;
        PointPercentPlusBtn.IsEnabled = hasSel;
        RemovePointBtn.IsEnabled = _vm.CanRemoveSelectedPoint;
    }

    private void OnEditorSelectionChanged(object? sender, int index)
    {
        _vm?.SelectPointByIndex(index);
        UpdateSelectedPointBar();
    }

    private void OnEditorPointDragging(object? sender, (int Index, double TempC, double Percent) drag)
    {
        if (_vm is null || drag.Index < 0 || drag.Index >= _vm.Points.Count)
        {
            return;
        }

        _vm.Points[drag.Index].TempC = drag.TempC;
        _vm.Points[drag.Index].Percent = drag.Percent;
        _vm.SelectPointByIndex(drag.Index);
        UpdateSelectedPointBar();
        UpdateLive();
    }

    private void OnEditorPointsChanged(object? sender, (IReadOnlyList<CurvePoint> Points, int SelectedIndex) change)
    {
        if (_vm is null)
        {
            return;
        }

        _vm.ReplacePointsFromCanvas(change.Points, change.SelectedIndex);
        LoadEditorPoints();
        UpdateLive();
    }

    private void OnLiveUpdated(object? sender, EventArgs e) => UpdateLive();

    private void UpdateLive()
    {
        if (_vm is null)
        {
            return;
        }

        LiveTemp.Text = _vm.CurrentTempC is { } c ? $"{c:0}" : "—";
        ActualLevel.Text = FanLevels.IsSupported(_vm.CurrentLevel)
            ? FanLevels.DisplayLabel(_vm.CurrentLevel)
            : "—";

        if (_vm.ControlTempC is { } t && _vm.CurrentCurvePercent is { } pct && _vm.CurrentTranslatedLevel is { } lvl)
        {
            CurveLevel.Text = $"{pct:0}% → {FanLevels.ShortLabel(lvl)}";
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

            case nameof(CurvesViewModel.HysteresisC):
            case nameof(CurvesViewModel.HysteresisLabel):
                HysteresisText.Text = _vm.HysteresisLabel;
                break;

            case nameof(CurvesViewModel.SelectedProfile):
                ProfileCombo.SelectedItem = _vm.SelectedProfile;
                break;

            case nameof(CurvesViewModel.SelectedPoint):
            case nameof(CurvesViewModel.SelectedTempLabel):
            case nameof(CurvesViewModel.SelectedPercentLabel):
                UpdateSelectedPointBar();
                break;

            case nameof(CurvesViewModel.PointsVersion):
                LoadEditorPoints();
                UpdateLive();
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
            LoadEditorPoints();
            UpdateLive();
        }
    }

    private void OnHysteresisMinus(object sender, RoutedEventArgs e) => _vm?.AdjustHysteresis(-1);

    private void OnHysteresisPlus(object sender, RoutedEventArgs e) => _vm?.AdjustHysteresis(1);

    private void OnTempMinus(object sender, RoutedEventArgs e) => _vm?.AdjustSelectedTemp(-1);

    private void OnTempPlus(object sender, RoutedEventArgs e) => _vm?.AdjustSelectedTemp(1);

    private void OnPercentMinus(object sender, RoutedEventArgs e) => _vm?.AdjustSelectedPercent(-5);

    private void OnPercentPlus(object sender, RoutedEventArgs e) => _vm?.AdjustSelectedPercent(5);

    private void OnRemovePoint(object sender, RoutedEventArgs e) => _vm?.RemoveSelectedPoint();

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
        LoadEditorPoints();
        UpdateLive();
    }

    private async void OnReset(object sender, RoutedEventArgs e)
    {
        if (_vm is null)
        {
            return;
        }

        await _vm.ResetCurveCommand.ExecuteAsync(null);
        LoadEditorPoints();
        UpdateLive();
    }
}
