using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ThinkFan.App.Backends;
using ThinkFan.App.Models;
using ThinkFan.App.Services;

namespace ThinkFan.App.ViewModels;

public sealed partial class ProfilesViewModel : ObservableObject
{
    private readonly IFanBackend _backend;
    private readonly IUiDispatcher _ui;

    public ProfilesViewModel(IFanBackend backend, IUiDispatcher ui)
    {
        _backend = backend;
        _ui = ui;
        _backend.TelemetryUpdated += (_, s) => _ui.Post(() =>
        {
            ActiveProfileId = s.ActiveProfileId;
            ActiveName = s.ActiveProfileName;
            CurrentMode = s.Mode;
        });
    }

    public ObservableCollection<FanProfile> Profiles { get; } = [];

    [ObservableProperty]
    public partial FanProfile? SelectedProfile { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatusMessage))]
    public partial string StatusMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ActiveProfileId { get; set; } = "balanced";

    public string ActiveName { get; private set; } = "—";

    public ControlMode CurrentMode { get; private set; } = ControlMode.Bios;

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

        ActiveProfileId = profile.Id;
        ActiveName = profile.Name;
        var mode = _backend.Latest?.Mode ?? CurrentMode;
        StatusMessage = mode switch
        {
            ControlMode.Smart => $"“{profile.Name}” is now active ({profile.PointsLabel}).",
            ControlMode.Manual => $"“{profile.Name}” selected for Smart mode (fan remains in Manual).",
            _ => $"“{profile.Name}” selected for Smart mode (firmware remains in control).",
        };
        ProfilesChanged?.Invoke(this, EventArgs.Empty);
    }
}
