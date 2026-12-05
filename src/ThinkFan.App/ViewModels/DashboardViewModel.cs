using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ThinkFan.App.Backends;
using ThinkFan.App.Models;
using ThinkFan.App.Services;

namespace ThinkFan.App.ViewModels;

/// <summary>One real sample in the rolling history. Only valid service frames are recorded.</summary>
public sealed class HistorySample(DateTimeOffset t, double cpu, int level)
{
    public DateTimeOffset Timestamp { get; } = t;

    /// <summary>CPU sensor °C (EC 0x78), always present because the service validates it.</summary>
    public double CpuTempC { get; } = cpu;

    public int FanLevel { get; } = level;

    /// <summary>Seconds before "now"; the chart uses this as its x axis.</summary>
    public double AgeSeconds { get; set; }
}

public sealed partial class DashboardViewModel : ObservableObject
{
    /// <summary>History window length in seconds.</summary>
    public const int HistorySeconds = 300;

    private readonly IFanBackend _backend;
    private readonly IUiDispatcher _ui;

    public DashboardViewModel(IFanBackend backend, IUiDispatcher ui)
    {
        _backend = backend;
        _ui = ui;
        _backend.TelemetryUpdated += OnTelemetry;
        _backend.ConnectionChanged += OnConnectionChanged;
        History.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HistoryVersion));
    }

    /// <summary>Bumps whenever the history collection changes so the chart can repaint.</summary>
    public int HistoryVersion => History.Count;

    /// <summary>Raised after a new sample lands so the page can repaint the chart.</summary>
    public event EventHandler? SampleAppended;

    public ObservableCollection<HistorySample> History { get; } = [];

    /// <summary>The backend this view model polls — exposed for page-level actions.</summary>
    public IFanBackend Backend => _backend;

    public ObservableCollection<FanProfile> QuickProfiles { get; } = [];

    // ---- live values (null until the service reports them) ----
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CpuTempDisplay))]
    public partial double? CpuTempC { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HottestDisplay))]
    public partial double? HottestC { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FanRpmDisplay))]
    public partial int FanRpm { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FanLevelDisplay))]
    [NotifyPropertyChangedFor(nameof(FanLevelWords))]
    public partial int FanLevel { get; set; }

    [ObservableProperty]
    public partial string ActiveProfileName { get; set; } = "—";

    [ObservableProperty]
    public partial string ActiveProfileId { get; set; } = "balanced";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBiosMode))]
    [NotifyPropertyChangedFor(nameof(IsSmartMode))]
    [NotifyPropertyChangedFor(nameof(IsManualMode))]
    [NotifyPropertyChangedFor(nameof(ManualControlsEnabled))]
    public partial ControlMode Mode { get; set; } = ControlMode.Bios;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OwnerText))]
    [NotifyPropertyChangedFor(nameof(IsFailsafe))]
    [NotifyPropertyChangedFor(nameof(IsBiosOwned))]
    [NotifyPropertyChangedFor(nameof(FanLevelDisplay))]
    [NotifyPropertyChangedFor(nameof(FanLevelWords))]
    public partial ControlOwner Owner { get; set; } = ControlOwner.Unknown;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FanRpmDisplay))]
    [NotifyPropertyChangedFor(nameof(FanLevelDisplay))]
    [NotifyPropertyChangedFor(nameof(FanLevelWords))]
    public partial bool TelemetryValid { get; set; }

    [ObservableProperty]
    public partial bool WritesEnabled { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotice))]
    public partial string? ServiceNotice { get; set; }

    /// <summary>Failsafe threshold as enforced by the service; not editable.</summary>
    public double FailsafeThresholdC => FanSafety.ThresholdC;

    /// <summary>Threshold text for the failsafe card, e.g. "Firmware at 105 °C".</summary>
    public string FailsafeShortLabel => FanSafety.Description;

    /// <summary>Threshold chip in Settings, e.g. "105 °C".</summary>
    public string FailsafeThresholdLabel => FanSafety.ThresholdLabel;

    /// <summary>Selected manual level; only 2 or 5 exist.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ManualLevelWords))]
    public partial int ManualLevel { get; set; } = FanLevels.Low;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatusMessage))]
    public partial string StatusMessage { get; set; } = string.Empty;

    // ---- derived display strings ----
    public string CpuTempDisplay => CpuTempC is { } c ? $"{c:0}" : "—";

    public string HottestDisplay => HottestC is { } c ? $"{c:0}" : "—";

    public string FanRpmDisplay => TelemetryValid ? FanRpm.ToString("N0") : "—";

    /// <summary>BIOS ownership reports the raw 0x80 sentinel, which is not a level; show it honestly.</summary>
    public string FanLevelDisplay => !TelemetryValid
        ? "Level —"
        : Owner == ControlOwner.Bios
            ? "Firmware auto"
            : FanLevels.IsSupported(FanLevel) ? FanLevels.DisplayLabel(FanLevel) : "Level —";

    public string FanLevelWords => !TelemetryValid
        ? "No live reading"
        : Owner == ControlOwner.Bios
            ? "0x80"
            : FanLevels.IsSupported(FanLevel) ? FanLevels.WordFor(FanLevel) : "—";

    public string ManualLevelWords => FanLevels.Describe(ManualLevel);

    public string OwnerText => Owner switch
    {
        ControlOwner.Bios => "Firmware in control",
        ControlOwner.ThinkFan => "ThinkFan in control",
        ControlOwner.Failsafe => "Safety stop",
        ControlOwner.External => "External / unconfirmed",
        _ => "No telemetry",
    };

    public bool IsFailsafe => Owner == ControlOwner.Failsafe;

    public bool IsBiosOwned => Owner == ControlOwner.Bios;

    public bool IsBiosMode => Mode == ControlMode.Bios;

    public bool IsSmartMode => Mode == ControlMode.Smart;

    public bool IsManualMode => Mode == ControlMode.Manual;

    /// <summary>Manual level buttons are only live in Manual mode with writes enabled.</summary>
    public bool ManualControlsEnabled => Mode == ControlMode.Manual && WritesEnabled;

    public bool HasNotice => !string.IsNullOrEmpty(ServiceNotice);

    public bool HasStatusMessage => !string.IsNullOrEmpty(StatusMessage);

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

            CpuTempC = null;
            HottestC = null;
            FanRpm = 0;
            FanLevel = 0;
            Mode = ControlMode.Bios;
            Owner = ControlOwner.Unknown;
            TelemetryValid = false;
            WritesEnabled = false;
            ServiceNotice = _backend.ConnectionError;
        });
    }

    private void OnTelemetry(object? sender, TelemetrySnapshot s)
    {
        // Backends raise this from their own polling thread; marshal to the UI thread before
        // touching observable state or the History collection.
        _ui.Post(() =>
        {
            CpuTempC = s.CpuTempC;
            HottestC = s.HottestC;
            FanRpm = s.FanRpm;
            FanLevel = s.FanLevel;
            Mode = s.Mode;
            Owner = s.Owner;
            ActiveProfileId = s.ActiveProfileId;
            ActiveProfileName = s.ActiveProfileName;
            TelemetryValid = s.TelemetryValid;
            WritesEnabled = s.WritesEnabled;
            ServiceNotice = s.Notice;

            if (s.TelemetryValid && s.CpuTempC is { } cpu)
            {
                AppendHistory(s, cpu);
                SampleAppended?.Invoke(this, EventArgs.Empty);
            }
        });
    }

    private void AppendHistory(TelemetrySnapshot s, double cpu)
    {
        History.Add(new HistorySample(s.Timestamp, cpu, s.FanLevel));

        var cutoff = s.Timestamp - TimeSpan.FromSeconds(HistorySeconds);
        while (History.Count > 0 && History[0].Timestamp < cutoff)
        {
            History.RemoveAt(0);
        }

        var now = s.Timestamp;
        foreach (var h in History)
        {
            h.AgeSeconds = (now - h.Timestamp).TotalSeconds;
        }
    }

    public void LoadProfiles(IEnumerable<FanProfile> profiles)
    {
        QuickProfiles.Clear();
        foreach (var p in profiles)
        {
            QuickProfiles.Add(p);
        }
    }

    [RelayCommand]
    private async Task SelectModeAsync(string? modeTag)
    {
        if (!Enum.TryParse<ControlMode>(modeTag, ignoreCase: true, out var mode))
        {
            return;
        }

        var error = await _backend.SetModeAsync(mode).ConfigureAwait(true);
        if (error is not null)
        {
            StatusMessage = error;
            return;
        }

        Mode = mode;
        StatusMessage = mode switch
        {
            ControlMode.Bios => "Handed the fan back to the firmware.",
            ControlMode.Smart => $"Smart — {ActiveProfileName} curve.",
            _ => $"Manual — {FanLevels.Describe(FanLevel)}.",
        };
    }

    [RelayCommand]
    private async Task ActivateQuickProfileAsync(FanProfile? profile)
    {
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
        ActiveProfileName = profile.Name;
        StatusMessage = Mode switch
        {
            ControlMode.Smart => $"{profile.Name} active ({profile.PointsLabel}).",
            ControlMode.Manual => $"{profile.Name} selected for Smart mode (fan remains in Manual).",
            _ => $"{profile.Name} selected for Smart mode (firmware remains in control).",
        };
        ProfilesChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Raised when the active profile changes so other pages can follow along.</summary>
    public event EventHandler? ProfilesChanged;

    [RelayCommand]
    private async Task CommitManualLevelAsync()
    {
        var error = await _backend.SetManualLevelAsync(ManualLevel).ConfigureAwait(true);
        StatusMessage = error ?? $"Manual — {FanLevels.Describe(ManualLevel)}.";
    }
}
