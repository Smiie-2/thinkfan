using Avalonia.Controls;
using Avalonia.Interactivity;
using ThinkFan.App.Models;
using ThinkFan.App.ViewModels;

namespace ThinkFan.App.Views;

public partial class ProfilesView : UserControl, IThinkFanView
{
    private readonly ProfilesViewModel _vm = null!;

    public ProfilesView()
    {
        InitializeComponent();
    }

    public ProfilesView(ShellViewModel shell) : this()
    {
        _vm = shell.Profiles;
        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        await _vm.RefreshAsync();
        ProfileList.ItemsSource = _vm.Profiles;
        ProfileList.SelectedItem = _vm.SelectedProfile;
        ShowDetail(_vm.SelectedProfile);
    }

    public void Detach() { }

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (ProfileList.SelectedItem is not FanProfile profile) return;
        _vm.SelectedProfile = profile;
        ShowDetail(profile);
    }

    private void ShowDetail(FanProfile? profile)
    {
        if (profile is null)
        {
            DetailName.Text = "No profile selected";
            DetailDescription.Text = string.Empty;
            DetailCurve.ItemsSource = null;
            return;
        }

        DetailName.Text = profile.Name;
        DetailDescription.Text = profile.Description;
        DetailMode.Text = profile.ModeLabel;
        DetailThreshold.Text = profile.HysteresisLabel;
        DetailPoints.Text = "0–7 / 0x40";
        DetailBuiltIn.Text = "Yes";
        DetailRange.Text = $"{FanCurve.MinTempC:0}–{FanCurve.MaxTempC:0} °C";
        DetailCurve.ItemsSource = profile.Curve.Select(p => p.Clone()).ToList();
    }

    private async void OnActivate(object? sender, RoutedEventArgs e)
    {
        await _vm.ActivateProfileCommand.ExecuteAsync(_vm.SelectedProfile);
        StatusText.Text = _vm.StatusMessage;
    }
}
