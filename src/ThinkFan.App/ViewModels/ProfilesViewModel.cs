using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ThinkFan.App.Backends;
using ThinkFan.App.Models;

namespace ThinkFan.App.ViewModels;

public sealed partial class ProfilesViewModel : ObservableObject
{
    private readonly IFanBackend _backend;

    public ProfilesViewModel(IFanBackend backend)
    {
        _backend = backend;
    }

    public ObservableCollection<FanProfile> Profiles { get; } = [];

    [ObservableProperty]
    public partial FanProfile? SelectedProfile { get; set; }

    [ObservableProperty]
    public partial string StatusMessage { get; set; } = string.Empty;

    public string ActiveName { get; private set; } = "Balanced";

    /// <summary>Raised after profile list changed so Dashboard refreshes its quick list.</summary>
    public event EventHandler? ProfilesChanged;

    public async Task RefreshAsync()
    {
        var list = await _backend.GetProfilesAsync().ConfigureAwait(true);
        var previouslySelected = SelectedProfile?.Id;

        Profiles.Clear();
        foreach (var p in list)
        {
            Profiles.Add(p);
        }

        SelectedProfile = Profiles.FirstOrDefault(p => p.Id == previouslySelected) ?? Profiles.FirstOrDefault();
    }

    [RelayCommand]
    private async Task ActivateProfileAsync(FanProfile? profile)
    {
        profile ??= SelectedProfile;
        if (profile is null)
        {
            return;
        }

        await _backend.ActivateProfileAsync(profile.Id).ConfigureAwait(true);
        ActiveName = profile.Name;
        StatusMessage = $"“{profile.Name}” is now active.";
        ProfilesChanged?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private async Task DuplicateProfileAsync(FanProfile? profile)
    {
        profile ??= SelectedProfile;
        if (profile is null)
        {
            return;
        }

        var copy = await _backend.DuplicateProfileAsync(profile.Id, $"{profile.Name} copy").ConfigureAwait(true);
        await RefreshAsync().ConfigureAwait(true);
        SelectedProfile = Profiles.FirstOrDefault(p => p.Id == copy.Id) ?? SelectedProfile;
        StatusMessage = $"Duplicated as “{copy.Name}”.";
        ProfilesChanged?.Invoke(this, EventArgs.Empty);
    }
}
