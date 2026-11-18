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
        _vm.LiveUpdated += OnLiveUpdated;
        _vm.PropertyChanged += OnVmPropertyChanged;

        HintText.Text = _vm.Hint;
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
        PointsSummary.Text = _vm.PointsSummary;
        UpdateDirtyBadge();
    }

    private void OnEditorPointsChanged(object? sender, IReadOnlyList<CurvePoint> points)
    {
        if (_vm is null)
        {
            return;
        }

        _vm.SetPoints(points);
        PointsSummary.Text = _vm.PointsSummary;
        UpdateDirtyBadge();
    }

    private void OnLiveUpdated(object? sender, EventArgs e) => UpdateLive();

    private void UpdateLive()
    {
        if (_vm is null)
        {
            return;
        }

        LiveTemp.Text = $"{_vm.CurrentTempC:0}";
        ActualLevel.Text = $"Level {_vm.CurrentLevel}";

        var curveLevel = 0;
        if (_vm.Points.Count > 0)
        {
            var fc = new FanCurve();
            fc.Replace(_vm.Points);
            curveLevel = fc.LevelAt(_vm.CurrentTempC);
        }

        CurveLevel.Text = $"Level {curveLevel}";

        Editor.CurrentTempC = _vm.CurrentTempC;
        Editor.Redraw();
    }

    private void UpdateDirtyBadge()
    {
        DirtyBadge.Visibility = _vm?.IsDirty == true ? Visibility.Visible : Visibility.Collapsed;
    }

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

    private async void OnSave(object sender, RoutedEventArgs e)
    {
        if (_vm is null)
        {
            return;
        }

        await _vm.SaveCurveCommand.ExecuteAsync(null);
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
        HintText.Text = _vm.Hint;
    }

    private async void OnReset(object sender, RoutedEventArgs e)
    {
        if (_vm is null)
        {
            return;
        }

        await _vm.ResetCurveCommand.ExecuteAsync(null);
        LoadEditorPoints();
        HintText.Text = _vm.Hint;
    }
}
