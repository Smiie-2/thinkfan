using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ThinkFan.App.Backends;
using ThinkFan.App.Models;
using ThinkFan.App.Services;

namespace ThinkFan.App.ViewModels;

/// <summary>One sample in the 5-minute rolling history.</summary>
public sealed class HistorySample(DateTimeOffset t, double cpu, int level)
{
    public DateTimeOffset Timestamp { get; } = t;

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

    // ---- live values ----
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CpuTempDisplay))]
    public partial double CpuTempC { get; set; } = 46;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MainboardTempDisplay))]
    public partial double MainboardTempC { get; set; } = 38;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SsdTempDisplay))]
    public partial double SsdTempC { get; set; } = 36;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FanRpmDisplay))]
    public partial int FanRpm { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FanLevelDisplay))]
    [NotifyPropertyChangedFor(nameof(FanLevelWords))]
    public partial int FanLevel { get; set; }

    [ObservableProperty]
    public partial string ActiveProfileName { get; set; } = "Balanced";

    [ObservableProperty]
    public partial string ActiveProfileId { get; set; } = "balanced";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBiosMode))]
    [NotifyPropertyChangedFor(nameof(IsSmartMode))]
    [NotifyPropertyChangedFor(nameof(IsManualMode))]
    public partial ControlMode Mode { get; set; } = ControlMode.Smart;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OwnerText))]
    [NotifyPropertyChangedFor(nameof(IsFailsafe))]
    [NotifyPropertyChangedFor(nameof(IsBiosOwned))]
    public partial ControlOwner Owner { get; set; } = ControlOwner.ThinkFan;

    [ObservableProperty]
    public partial double FailsafeThresholdC { get; set; } = FanSafety.ThresholdC;

    /// <summary>Threshold text for the failsafe card, e.g. "Max at 105 °C".</summary>
    public string FailsafeShortLabel => FanSafety.Description;

    /// <summary>Threshold chip in Settings, e.g. "105 °C".</summary>
    public string FailsafeThresholdLabel => FanSafety.ThresholdLabel;

    /// <summary>Manual slider position (0-7).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ManualLevelWords))]
    public partial int ManualLevel { get; set; } = 2;

    [ObservableProperty]
    public partial string StatusMessage { get; set; } = string.Empty;

    // ---- derived display strings ----
    public string CpuTempDisplay => $"{CpuTempC:0}";

    public string MainboardTempDisplay => $"{MainboardTempC:0}";

    public string SsdTempDisplay => $"{SsdTempC:0}";

    public string FanRpmDisplay => FanRpm.ToString("N0");

    public string FanLevelDisplay => $"Level {FanLevel} / 7";

    public string FanLevelWords => FanLevels.Describe(FanLevel);

    public string ManualLevelWords => FanLevels.Describe(ManualLevel);

    public string OwnerText => Owner switch
    {
        ControlOwner.Bios => "BIOS in control",
        ControlOwner.ThinkFan => "ThinkFan in control",
        _ => "Failsafe",
    };

    public bool IsFailsafe => Owner == ControlOwner.Failsafe;

    public bool IsBiosOwned => Owner == ControlOwner.Bios;

    public bool IsBiosMode => Mode == ControlMode.Bios;

    public bool IsSmartMode => Mode == ControlMode.Smart;

    public bool IsManualMode => Mode == ControlMode.Manual;

    /// <summary>True when the manual slider should be interactive.</summary>
    public bool ManualControlsEnabled => Mode == ControlMode.Manual;

    private void OnTelemetry(object? sender, TelemetrySnapshot s)
    {
        // Backends raise this from their own timer thread; marshal to the UI thread before
        // touching observable state or the History collection.
        _ui.Post(() =>
        {
            CpuTempC = s.CpuTempC;
            MainboardTempC = s.MainboardTempC;
            SsdTempC = s.SsdTempC;
            FanRpm = s.FanRpm;
            FanLevel = s.FanLevel;
            Mode = s.Mode;
            Owner = s.Owner;
            ActiveProfileName = s.ActiveProfileName;
            FailsafeThresholdC = s.FailsafeThresholdC;

            AppendHistory(s);
            SampleAppended?.Invoke(this, EventArgs.Empty);
        });
    }

    private void AppendHistory(TelemetrySnapshot s)
    {
        History.Add(new HistorySample(s.Timestamp, s.CpuTempC, s.FanLevel));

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
        foreach (var p in profiles.Where(p => p.IsBuiltIn))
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

        await _backend.SetModeAsync(mode).ConfigureAwait(true);
        Mode = mode;
        StatusMessage = mode switch
        {
            ControlMode.Bios => "Handed the fan back to the BIOS.",
            ControlMode.Smart => $"Smart mode — following the {ActiveProfileName} curve.",
            _ => $"Manual — fixed at level {FanLevel}.",
        };
    }

    [RelayCommand]
    private async Task ActivateQuickProfileAsync(FanProfile? profile)
    {
        if (profile is null)
        {
            return;
        }

        await _backend.ActivateProfileAsync(profile.Id).ConfigureAwait(true);
        ActiveProfileId = profile.Id;
        ActiveProfileName = profile.Name;
        StatusMessage = $"{profile.Name} profile active.";
        ProfilesChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Fill the history with plausible back-dated samples so the chart is legible the moment the
    /// window opens. Marked as demo data: real samples splice on top of it within the first minute.
    /// </summary>
    public void SeedDemoHistory()
    {
        if (History.Count > 0)
        {
            return;
        }

        var now = DateTimeOffset.Now;
        var rand = new Random(7);
        double temp = 48;
        var level = 2;

        for (var i = HistorySeconds; i >= 0; i -= 5)
        {
            // Plateaus with a couple of ramps, like real work.
            var phase = (HistorySeconds - i) / 60.0;
            var target = phase switch
            {
                < 1 => 47,
                < 2 => 63,
                < 3 => 71,
                < 4 => 55,
                _ => 52,
            };

            temp += (target - temp) * 0.22 + (rand.NextDouble() - 0.5) * 1.1;
            level = temp switch
            {
                < 50 => 1,
                < 56 => 2,
                < 62 => 3,
                < 70 => 4,
                < 78 => 5,
                _ => 6,
            };

            var t = now.AddSeconds(-i);
            History.Add(new HistorySample(t, Math.Round(temp, 1), level) { AgeSeconds = i });
        }
    }

    /// <summary>Raised when the active profile changes so other pages can follow along.</summary>
    public event EventHandler? ProfilesChanged;

    [RelayCommand]
    private async Task CommitManualLevelAsync()
    {
        await _backend.SetManualLevelAsync(ManualLevel).ConfigureAwait(true);
        StatusMessage = $"Manual — {FanLevels.Describe(ManualLevel)}.";
    }
}
