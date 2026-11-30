using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ThinkFan.App.Backends;
using ThinkFan.App.Models;
using ThinkFan.App.Services;
using ThinkFan.Ipc;

namespace ThinkFan.App.ViewModels;

/// <summary>
/// Multi-point % curve editor for the three built-in profiles. The user authors a smooth
/// percentage curve (0–100 %) and downward hysteresis (0–10 °C); the service validates and
/// translates it into discrete ThinkPad EC levels 0–7 and Disengaged (0x40).
/// </summary>
public sealed partial class CurvesViewModel : ObservableObject
{
    private readonly IFanBackend _backend;
    private readonly IUiDispatcher _ui;
    private int _pointsVersion;

    public CurvesViewModel(IFanBackend backend, IUiDispatcher ui)
    {
        _backend = backend;
        _ui = ui;
        _backend.TelemetryUpdated += OnTelemetry;
        _backend.ConnectionChanged += OnConnectionChanged;
    }

    public ObservableCollection<CurvePoint> Points { get; } = [];

    public ObservableCollection<FanProfile> Profiles { get; } = [];

    public double FailsafeTempC => FanSafety.ThresholdC;

    [ObservableProperty]
    public partial FanProfile? SelectedProfile { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedPoint))]
    [NotifyPropertyChangedFor(nameof(CanRemoveSelectedPoint))]
    [NotifyPropertyChangedFor(nameof(SelectedTempLabel))]
    [NotifyPropertyChangedFor(nameof(SelectedPercentLabel))]
    [NotifyPropertyChangedFor(nameof(SelectedTranslatedLabel))]
    public partial CurvePoint? SelectedPoint { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HysteresisLabel))]
    [NotifyPropertyChangedFor(nameof(PointsSummary))]
    public partial int HysteresisC { get; set; } = 2;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurrentCurvePercent))]
    [NotifyPropertyChangedFor(nameof(CurrentTranslatedLevel))]
    public partial double? CurrentTempC { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurrentCurvePercent))]
    [NotifyPropertyChangedFor(nameof(CurrentTranslatedLevel))]
    public partial double? CurrentHottestC { get; set; }

    [ObservableProperty]
    public partial int CurrentLevel { get; set; }

    [ObservableProperty]
    public partial string Hint { get; set; } =
        "Click plot to add a point · drag handles to shape the % curve · right-click to remove. Saved curves translate to EC levels 0–7 and Disengaged (0x40).";

    [ObservableProperty]
    public partial bool IsDirty { get; set; }

    [ObservableProperty]
    public partial bool IsSaving { get; set; }

    public bool HasSelectedPoint => SelectedPoint is not null;

    public bool CanRemoveSelectedPoint => SelectedPoint is not null && Points.Count > FanCurvePolicy.MinPoints;

    public string HysteresisLabel => $"{HysteresisC} °C";

    public string SelectedTempLabel => SelectedPoint is { } pt ? $"{pt.TempC:0.#} °C" : "—";

    public string SelectedPercentLabel => SelectedPoint is { } pt ? $"{pt.Percent:0.#} %" : "—";

    public string SelectedTranslatedLabel =>
        SelectedPoint is { } pt ? $"→ {FanLevels.DisplayLabel(pt.EcLevel)}" : string.Empty;

    public double? ControlTempC => CurrentHottestC ?? CurrentTempC;

    public double? CurrentCurvePercent
    {
        get
        {
            if (ControlTempC is not { } temp || Points.Count == 0)
            {
                return null;
            }

            return FanCurvePolicy.EvaluatePercent(Points.Select(p => p.ToDto()).ToArray(), temp);
        }
    }

    public int? CurrentTranslatedLevel =>
        CurrentCurvePercent is { } pct ? FanCurvePolicy.PercentToEcLevel(pct) : null;

    public int PointsVersion => _pointsVersion;

    public string PointsSummary
    {
        get
        {
            if (SelectedProfile is null || Points.Count == 0)
            {
                return "No profile selected";
            }

            return $"{Points.Count} points · {HysteresisC} °C hysteresis · " +
                   $"{FanLevels.ShortLabel(Points[0].EcLevel)}–{FanLevels.ShortLabel(Points[^1].EcLevel)}";
        }
    }

    /// <summary>Raised when live temp/level changes so the editor can move the live marker.</summary>
    public event EventHandler? LiveUpdated;

    /// <summary>Raised after a curve is successfully saved to the service.</summary>
    public event EventHandler? ThresholdSaved;

    public void BumpVersion()
    {
        _pointsVersion++;
        OnPropertyChanged(nameof(PointsVersion));
        OnPropertyChanged(nameof(PointsSummary));
        OnPropertyChanged(nameof(CanRemoveSelectedPoint));
        OnPropertyChanged(nameof(CurrentCurvePercent));
        OnPropertyChanged(nameof(CurrentTranslatedLevel));
        NotifySelectedChanged();
    }

    private void NotifySelectedChanged()
    {
        OnPropertyChanged(nameof(HasSelectedPoint));
        OnPropertyChanged(nameof(CanRemoveSelectedPoint));
        OnPropertyChanged(nameof(SelectedTempLabel));
        OnPropertyChanged(nameof(SelectedPercentLabel));
        OnPropertyChanged(nameof(SelectedTranslatedLabel));
    }

    private void OnConnectionChanged(object? sender, EventArgs e)
    {
        if (_backend.IsConnected)
        {
            return;
        }

        _ui.Post(() =>
        {
            if (_backend.IsConnected)
            {
                return;
            }

            CurrentTempC = null;
            CurrentHottestC = null;
            CurrentLevel = 0;
            LiveUpdated?.Invoke(this, EventArgs.Empty);
        });
    }

    private void OnTelemetry(object? sender, TelemetrySnapshot s)
    {
        _ui.Post(() =>
        {
            CurrentTempC = s.TelemetryValid ? s.CpuTempC : null;
            CurrentHottestC = s.TelemetryValid ? s.HottestC : null;
            CurrentLevel = s.TelemetryValid ? s.FanLevel : 0;
            LiveUpdated?.Invoke(this, EventArgs.Empty);
        });
    }

    partial void OnSelectedProfileChanged(FanProfile? value) => LoadFrom(value);

    partial void OnSelectedPointChanged(CurvePoint? value) => NotifySelectedChanged();

    private void LoadFrom(FanProfile? profile)
    {
        Points.Clear();
        if (profile is not null)
        {
            foreach (var p in profile.Curve)
            {
                Points.Add(p.Clone());
            }

            HysteresisC = profile.HysteresisC;
        }
        else
        {
            HysteresisC = 2;
        }

        SelectedPoint = Points.FirstOrDefault();
        IsDirty = false;
        BumpVersion();
    }

    public async Task RefreshAsync()
    {
        var list = await _backend.GetProfilesAsync().ConfigureAwait(true);
        var selectedId = SelectedProfile?.Id;
        var preserveDirty = IsDirty;
        var dirtyPoints = preserveDirty ? Points.Select(p => p.Clone()).ToList() : null;
        var dirtyHyst = HysteresisC;

        Profiles.Clear();
        foreach (var p in list)
        {
            Profiles.Add(p);
        }

        SelectedProfile = Profiles.FirstOrDefault(p => p.Id == selectedId) ?? Profiles.FirstOrDefault();
        if (preserveDirty && dirtyPoints is not null && SelectedProfile is not null)
        {
            Points.Clear();
            foreach (var p in dirtyPoints)
            {
                Points.Add(p);
            }

            HysteresisC = dirtyHyst;
            SelectedPoint = Points.FirstOrDefault();
            IsDirty = ComputeDirty();
            BumpVersion();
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

    public void SelectPointByIndex(int index)
    {
        SelectedPoint = index >= 0 && index < Points.Count ? Points[index] : null;
    }

    public void ReplacePointsFromCanvas(IReadOnlyList<CurvePoint> points, int selectedIndex)
    {
        Points.Clear();
        foreach (var p in points.OrderBy(pt => pt.TempC))
        {
            Points.Add(p.Clone());
        }

        SelectPointByIndex(selectedIndex >= 0 && selectedIndex < Points.Count ? selectedIndex : 0);
        IsDirty = ComputeDirty();
        BumpVersion();
    }

    public void AdjustSelectedTemp(double deltaC)
    {
        if (SelectedPoint is null)
        {
            return;
        }

        var index = Points.IndexOf(SelectedPoint);
        if (index < 0)
        {
            return;
        }

        var min = index > 0 ? Points[index - 1].TempC + FanCurvePolicy.MinPointSpacingC : FanCurve.MinTempC;
        var max = index < Points.Count - 1 ? Points[index + 1].TempC - FanCurvePolicy.MinPointSpacingC : FanCurve.MaxTempC;
        SelectedPoint.TempC = Math.Clamp(Math.Round(SelectedPoint.TempC + deltaC, 1), min, max);
        IsDirty = ComputeDirty();
        BumpVersion();
    }

    public void AdjustSelectedPercent(double deltaPct)
    {
        if (SelectedPoint is null)
        {
            return;
        }

        SelectedPoint.Percent = Math.Clamp(Math.Round(SelectedPoint.Percent + deltaPct, 1), 0.0, 100.0);
        IsDirty = ComputeDirty();
        BumpVersion();
    }

    public void AdjustHysteresis(int deltaC)
    {
        HysteresisC = Math.Clamp(HysteresisC + deltaC, FanCurvePolicy.MinHysteresisC, FanCurvePolicy.MaxHysteresisC);
        IsDirty = ComputeDirty();
        BumpVersion();
    }

    public void RemoveSelectedPoint()
    {
        if (SelectedPoint is null || Points.Count <= FanCurvePolicy.MinPoints)
        {
            return;
        }

        var idx = Points.IndexOf(SelectedPoint);
        if (idx < 0)
        {
            return;
        }

        Points.RemoveAt(idx);
        SelectPointByIndex(Math.Clamp(idx, 0, Points.Count - 1));
        IsDirty = ComputeDirty();
        BumpVersion();
    }

    private bool ComputeDirty()
    {
        if (SelectedProfile is null)
        {
            return false;
        }

        if (HysteresisC != SelectedProfile.HysteresisC || Points.Count != SelectedProfile.Curve.Count)
        {
            return true;
        }

        for (var i = 0; i < Points.Count; i++)
        {
            if (Math.Abs(Points[i].TempC - SelectedProfile.Curve[i].TempC) > 0.05 ||
                Math.Abs(Points[i].Percent - SelectedProfile.Curve[i].Percent) > 0.05)
            {
                return true;
            }
        }

        return false;
    }

    [RelayCommand]
    private Task SaveCurveAsync() => SaveCoreAsync();

    private async Task<bool> SaveCoreAsync()
    {
        if (SelectedProfile is null || IsSaving)
        {
            return false;
        }

        IsSaving = true;
        try
        {
            var error = await _backend.SetCurveAsync(SelectedProfile.Id, Points.ToList(), HysteresisC)
                .ConfigureAwait(true);
            if (error is not null)
            {
                Hint = $"Not saved: {error}";
                return false;
            }

            SelectedProfile.Curve = Points.Select(p => p.Clone()).ToList();
            SelectedProfile.HysteresisC = HysteresisC;
            IsDirty = false;
            Hint = $"Saved — “{SelectedProfile.Name}” ({Points.Count} pts, {HysteresisC} °C hysteresis).";
            BumpVersion();
            ThresholdSaved?.Invoke(this, EventArgs.Empty);
            return true;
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
        Hint = "Reverted to the saved curve.";
    }

    [RelayCommand]
    private async Task ResetCurveAsync()
    {
        if (SelectedProfile is null || IsSaving)
        {
            return;
        }

        var defaults = FanProfile.CreateDefaults().FirstOrDefault(p => p.Id == SelectedProfile.Id)
            ?? FanProfile.CreateDefaults().First();
        Points.Clear();
        foreach (var p in defaults.Curve)
        {
            Points.Add(p.Clone());
        }

        HysteresisC = defaults.HysteresisC;
        SelectedPoint = Points.FirstOrDefault();
        if (await SaveCoreAsync().ConfigureAwait(true))
        {
            Hint = $"Reset “{SelectedProfile.Name}” to its default curve.";
        }
    }
}
