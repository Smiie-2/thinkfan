using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ThinkFan.App.Backends;
using ThinkFan.App.Models;
using ThinkFan.App.Services;

namespace ThinkFan.App.ViewModels;

public sealed partial class CurvesViewModel : ObservableObject
{
    private readonly IFanBackend _backend;
    private readonly IUiDispatcher _ui;

    public CurvesViewModel(IFanBackend backend, IUiDispatcher ui)
    {
        _backend = backend;
        _ui = ui;
        _backend.TelemetryUpdated += OnTelemetry;
    }

    public ObservableCollection<CurvePoint> Points { get; } = [];

    public ObservableCollection<FanProfile> Profiles { get; } = [];

    public double FailsafeTempC => FanSafety.ThresholdC;

    [ObservableProperty]
    public partial FanProfile? SelectedProfile { get; set; }

    [ObservableProperty]
    public partial double CurrentTempC { get; set; } = 46;

    [ObservableProperty]
    public partial int CurrentLevel { get; set; }

    [ObservableProperty]
    public partial string Hint { get; set; } =
        "Drag a point to reshape the curve. Right-click a point to remove it; click empty space to add one.";

    [ObservableProperty]
    public partial bool IsDirty { get; set; }

    /// <summary>Bumped when the point set changes so the canvas repaints.</summary>
    public int PointsVersion => _pointsVersion;

    private int _pointsVersion;

    public void BumpVersion()
    {
        _pointsVersion++;
        OnPropertyChanged(nameof(PointsVersion));
        OnPropertyChanged(nameof(PointsSummary));
    }

    public string PointsSummary => Points.Count == 0
        ? "No points"
        : $"{Points.Count} points · {Points.Min(p => p.TempC):0}–{Points.Max(p => p.TempC):0} °C · max level {Points.Max(p => p.Level)}";

    /// <summary>Raised when live temp/level changes so the editor can move the "now" marker.</summary>
    public event EventHandler? LiveUpdated;

    private void OnTelemetry(object? sender, TelemetrySnapshot s)
    {
        _ui.Post(() =>
        {
            CurrentTempC = s.CpuTempC;
            CurrentLevel = s.FanLevel;
            LiveUpdated?.Invoke(this, EventArgs.Empty);
        });
    }

    partial void OnSelectedProfileChanged(FanProfile? value)
    {
        LoadPointsFrom(value);
    }

    private void LoadPointsFrom(FanProfile? profile)
    {
        Points.Clear();
        if (profile is null)
        {
            BumpVersion();
            return;
        }

        foreach (var p in profile.Curve.Points)
        {
            Points.Add(p.Clone());
        }

        IsDirty = false;
        BumpVersion();
    }

    public async Task RefreshAsync()
    {
        var list = await _backend.GetProfilesAsync().ConfigureAwait(true);
        Profiles.Clear();
        foreach (var p in list)
        {
            Profiles.Add(p);
        }

        if (SelectedProfile is null && Profiles.Count > 0)
        {
            SelectedProfile = Profiles[0];
        }
    }

    /// <summary>Follow the profile the dashboard made active.</summary>
    public void SyncToActiveProfile(string profileId)
    {
        var match = Profiles.FirstOrDefault(p => p.Id == profileId);
        if (match is not null && !ReferenceEquals(match, SelectedProfile))
        {
            SelectedProfile = match;
        }
    }

    /// <summary>Replace the working point set from the canvas after a drag, keeping it sorted.</summary>
    public void SetPoints(IEnumerable<CurvePoint> points)
    {
        var ordered = points.OrderBy(p => p.TempC).ToList();
        Points.Clear();
        foreach (var p in ordered)
        {
            Points.Add(p);
        }

        IsDirty = true;
        BumpVersion();
    }

    [RelayCommand]
    private async Task SaveCurveAsync()
    {
        if (SelectedProfile is null)
        {
            return;
        }

        await _backend.UpdateCurveAsync(SelectedProfile.Id, Points.ToList()).ConfigureAwait(true);
        SelectedProfile.Curve.Replace(Points.Select(p => p.Clone()));
        IsDirty = false;
        Hint = $"Saved to “{SelectedProfile.Name}”.";
        BumpVersion();
    }

    [RelayCommand]
    private void RevertCurve()
    {
        LoadPointsFrom(SelectedProfile);
        Hint = "Reverted to the saved curve.";
    }

    [RelayCommand]
    private async Task ResetCurveAsync()
    {
        if (SelectedProfile is null)
        {
            return;
        }

        var defaults = FanProfile.CreateDefaults().FirstOrDefault(p => p.Id == SelectedProfile.Id);
        var source = defaults ?? FanProfile.CreateDefaults().First(p => p.Id == "balanced");

        var pts = source.Curve.Points.Select(p => p.Clone()).ToList();
        SetPoints(pts);
        await SaveCurveAsync().ConfigureAwait(true);
        Hint = $"Reset “{SelectedProfile.Name}” to its default curve.";
    }
}
