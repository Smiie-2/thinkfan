using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using ThinkFan.App.Models;
using ThinkFan.App.ViewModels;

namespace ThinkFan.App.Views;

public sealed partial class ProfilesPage : Page
{
    private ProfilesViewModel? _vm;

    public ProfilesPage()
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

        _vm = shell.Profiles;
        await _vm.RefreshAsync();

        ProfileList.ItemsSource = _vm.Profiles;
        ProfileList.SelectedItem = _vm.SelectedProfile;
        ShowDetail(_vm.SelectedProfile);
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_vm is null || ProfileList.SelectedItem is not FanProfile profile)
        {
            return;
        }

        _vm.SelectedProfile = profile;
        ShowDetail(profile);
    }

    private void OnItemClick(object sender, ItemClickEventArgs e)
    {
        if (_vm is null || e.ClickedItem is not FanProfile profile)
        {
            return;
        }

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
        DetailPoints.Text = profile.Curve.Points.Count.ToString();
        DetailBuiltIn.Text = profile.IsBuiltIn ? "Yes" : "No";

        var pts = profile.Curve.Points;
        DetailRange.Text = pts.Count > 0
            ? $"{pts[0].TempC:0}–{pts[^1].TempC:0} °C"
            : "—";

        DetailCurve.ItemsSource = pts.Select(p => p.Clone()).ToList();
    }

    private async void OnActivate(object sender, RoutedEventArgs e)
    {
        if (_vm is null)
        {
            return;
        }

        await _vm.ActivateProfileCommand.ExecuteAsync(_vm.SelectedProfile);
        StatusText.Text = _vm.StatusMessage;
    }

    private async void OnDuplicate(object sender, RoutedEventArgs e)
    {
        if (_vm is null)
        {
            return;
        }

        await _vm.DuplicateProfileCommand.ExecuteAsync(_vm.SelectedProfile);
        ProfileList.SelectedItem = _vm.SelectedProfile;
        ShowDetail(_vm.SelectedProfile);
        StatusText.Text = _vm.StatusMessage;
    }
}
