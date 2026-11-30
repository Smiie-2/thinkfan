using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ThinkFan.App.Backends;
using ThinkFan.App.Models;
using ThinkFan.App.Services;

namespace ThinkFan.App.ViewModels;

/// <summary>
/// Curve editing for the three built-in profiles. The service's write allowlist is levels {2, 5,
/// 0x80}, so the only honest editable parameter is the temperature at which the profile steps from
/// level 2 to level 5. The editor exposes exactly that; it is validated locally and again by the
/// service (<c>SetThresholdMessage</c>), inside the 45–75 °C band.
/// </summary>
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

    /// <summary>Display curve: step from level 2 to level 5 at the threshold.</summary>
    public ObservableCollection<CurvePoint> Points { get; } = [];

    public ObservableCollection<FanProfile> Profiles { get; } = [];

    public double FailsafeTempC => FanSafety.ThresholdC;

    public int MinThresholdC => FanProfile.MinThresholdC;

    public int MaxThresholdC => FanProfile.MaxThresholdC;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ThresholdLabel))]
    public partial FanProfile? SelectedProfile { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ThresholdC))]
    [NotifyPropertyChangedFor(nameof(ThresholdLabel))]
    public partial double EditingThreshold { get; set; } = 56;

    [ObservableProperty]
    public partial double? CurrentTempC { get; set; }

    [ObservableProperty]
    public partial int CurrentLevel { get; set; }

    [ObservableProperty]
    public partial string Hint { get; set; } =
        "Drag the step marker (or the slider) to move the level-2 → level-5 transition. The service re-validates every save.";

    [ObservableProperty]
    public partial bool IsDirty { get; set; }

    [ObservableProperty]
    public partial bool IsSaving { get; set; }

    /// <summary>Threshold being edited, rounded to whole degrees inside the allowed band.</summary>
    public int ThresholdC => (int)Math.Round(EditingThreshold);

    public string ThresholdLabel => $"{ThresholdC} °C";

    /// <summary>Bumped when the point set changes so the canvas repaints.</summary>
    public int PointsVersion => _pointsVersion;

    private int _pointsVersion;

    public void BumpVersion()
    {
        _pointsVersion++;
        OnPropertyChanged(nameof(PointsVersion));
        OnPropertyChanged(nameof(PointsSummary));
    }

    public string PointsSummary => SelectedProfile is null
        ? "No profile selected"
        : $"Level 2 below {ThresholdC} °C · level 5 at {ThresholdC} °C and above";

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

    partial void OnSelectedProfileChanged(FanProfile? value) => LoadFrom(value);

    partial void OnEditingThresholdChanged(double value)
    {
        IsDirty = SelectedProfile is not null && ThresholdC != SelectedProfile.ThresholdC;
        RebuildDisplayPoints();
    }

    private void LoadFrom(FanProfile? profile)
    {
        EditingThreshold = profile?.ThresholdC ?? 56;
        IsDirty = false;
        RebuildDisplayPoints();
        BumpVersion();
    }

    private void RebuildDisplayPoints()
    {
        Points.Clear();
        Points.Add(new CurvePoint(FanCurve.MinTempC, FanLevels.Low));
        Points.Add(new CurvePoint(ThresholdC, FanLevels.High));
        OnPropertyChanged(nameof(ThresholdLabel));
        OnPropertyChanged(nameof(PointsSummary));
    }

    public async Task RefreshAsync()
    {
        var list = await _backend.GetProfilesAsync().ConfigureAwait(true);
        var selectedId = SelectedProfile?.Id;
        Profiles.Clear();
        foreach (var p in list)
        {
            Profiles.Add(p);
        }

        SelectedProfile = Profiles.FirstOrDefault(p => p.Id == selectedId) ?? Profiles.FirstOrDefault();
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

    /// <summary>Replace the working threshold from the drag-handle in the canvas.</summary>
    public void SetThresholdFromCanvas(double tempC)
    {
        EditingThreshold = Math.Clamp(Math.Round(tempC), MinThresholdC, MaxThresholdC);
    }

    [RelayCommand]
    private async Task SaveCurveAsync()
    {
        if (SelectedProfile is null || IsSaving)
        {
            return;
        }

        IsSaving = true;
        try
        {
            var error = await _backend.SetThresholdAsync(SelectedProfile.Id, ThresholdC).ConfigureAwait(true);
            if (error is not null)
            {
                Hint = $"Not saved: {error}";
                return;
            }

            SelectedProfile.ThresholdC = ThresholdC;
            IsDirty = false;
            Hint = $"Saved — “{SelectedProfile.Name}” boosts at {ThresholdC} °C.";
            BumpVersion();
        }
        finally
        {
            IsSaving = false;
        }
    }

    [RelayCommand]
    private void RevertCurve()
    {
        LoadFrom(SelectedProfile);
        Hint = "Reverted to the saved threshold.";
    }

    [RelayCommand]
    private async Task ResetCurveAsync()
    {
        if (SelectedProfile is null || IsSaving)
        {
            return;
        }

        var defaults = FanProfile.CreateDefaults().FirstOrDefault(p => p.Id == SelectedProfile.Id);
        var source = defaults ?? FanProfile.CreateDefaults().First();
        EditingThreshold = source.ThresholdC;
        await SaveCurveAsync().ConfigureAwait(true);
        Hint = $"Reset “{SelectedProfile.Name}” to its default ({source.ThresholdC} °C).";
    }
}
