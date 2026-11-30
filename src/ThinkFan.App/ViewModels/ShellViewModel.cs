using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using ThinkFan.App.Backends;
using ThinkFan.App.Services;

namespace ThinkFan.App.ViewModels;

/// <summary>One entry in the left navigation.</summary>
public sealed class NavItem(string tag, string label, string glyph)
{
    public string Tag { get; } = tag;

    public string Label { get; } = label;

    /// <summary>Segoe Fluent Icons glyph.</summary>
    public string Glyph { get; } = glyph;
}

/// <summary>Shell view model: owns the backend, the nav list, and shared state.</summary>
public sealed partial class ShellViewModel : ObservableObject
{
    private readonly IUiDispatcher _ui;

    public ShellViewModel(IFanBackend backend, IUiDispatcher ui)
    {
        _ui = ui;
        Backend = backend;
        Dashboard = new DashboardViewModel(backend, ui);
        Curves = new CurvesViewModel(backend, ui);
        Profiles = new ProfilesViewModel(backend, ui);
        backend.ConnectionChanged += (_, _) => _ui.Post(() => OnPropertyChanged(nameof(BackendBadge)));
        backend.ThresholdsChanged += (_, _) => _ui.Post(() => _ = SyncProfilesFromBackendAsync());
        Curves.ThresholdSaved += (_, _) => _ui.Post(() => _ = SyncProfilesFromBackendAsync());
    }

    private async Task SyncProfilesFromBackendAsync()
    {
        var profiles = await Backend.GetProfilesAsync().ConfigureAwait(true);
        Dashboard.LoadProfiles(profiles);
        await Profiles.RefreshAsync().ConfigureAwait(true);
    }

    public IFanBackend Backend { get; }

    public DashboardViewModel Dashboard { get; }

    public CurvesViewModel Curves { get; }

    public ProfilesViewModel Profiles { get; }

    public ObservableCollection<NavItem> NavItems { get; } =
    [
        new("dashboard", "Dashboard", "\uE80F"),
        new("curves", "Fan curves", "\uE9D9"),
        new("profiles", "Profiles", "\uE716"),
        new("automation", "Automation", "\uE945"),
        new("logs", "Logs", "\uE9D5"),
        new("settings", "Settings", "\uE713"),
    ];

    /// <summary>Pane footer text: the real link state, never a "simulator" claim.</summary>
    public string BackendBadge => Backend.IsConnected
        ? $"{Backend.DisplayName} · connected"
        : Backend.ConnectionError ?? "ThinkFan service not connected";

    public async Task InitializeAsync()
    {
        await Profiles.RefreshAsync().ConfigureAwait(true);
        await Backend.StartAsync().ConfigureAwait(true);
    }
}
