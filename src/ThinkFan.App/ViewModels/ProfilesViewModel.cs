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
    [NotifyPropertyChangedFor(nameof(HasStatusMessage))]
    public partial string StatusMessage { get; set; } = string.Empty;

    public string ActiveName { get; private set; } = "—";

    public bool HasStatusMessage => !string.IsNullOrEmpty(StatusMessage);

    /// <summary>Raised after the profile list changed so Dashboard refreshes its quick list.</summary>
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

        var error = await _backend.ActivateProfileAsync(profile.Id).ConfigureAwait(true);
        if (error is not null)
        {
            StatusMessage = error;
            return;
        }

        ActiveName = profile.Name;
        StatusMessage = $"“{profile.Name}” is now active — boosts at {profile.ThresholdC} °C.";
        ProfilesChanged?.Invoke(this, EventArgs.Empty);
    }
}
