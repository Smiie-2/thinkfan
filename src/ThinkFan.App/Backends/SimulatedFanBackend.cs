using ThinkFan.App.Models;

namespace ThinkFan.App.Backends;

/// <summary>
/// Phase-2 backend: a small thermal model that never touches hardware.
/// <para>
/// It simulates load bursts, heats a CPU mass, cools it in proportion to fan RPM, and honours the
/// same control semantics the real backend will expose (BIOS ownership, Smart curve, Manual level,
/// 105 °C failsafe). Everything the UI shows is produced here, so the whole app is demoable and
/// testable on a non-ThinkPad machine.
/// </para>
/// </summary>
public sealed class SimulatedFanBackend : IFanBackend
{
    private const double AmbientC = 28.0;
    private const double FailsafeThresholdC = FanSafety.ThresholdC;
    private const double FailsafeReleaseC = FanSafety.ReleaseC;

    private readonly List<FanProfile> _profiles = [.. FanProfile.CreateDefaults()];
    private readonly Random _random = new(20261118);
    private readonly Lock _gate = new();
    private readonly PeriodicTimer _timer = new(TimeSpan.FromSeconds(1));

    private CancellationTokenSource? _cts;
    private Task? _loop;

    // --- simulated physical state ---
    private double _cpuTempC = 58;
    private double _mainboardTempC = 41;
    private double _ssdTempC = 39;
    private double _load = 0.44;
    private double _loadTarget = 0.44;
    private int _tick;
    private int _fanLevel = 3;
    private int _fanRpm = FanLevels.Rpm(3);
    private double _rpmDisplay = FanLevels.Rpm(3);

    // --- control state ---
    private ControlMode _mode = ControlMode.Smart;
    private ControlOwner _owner = ControlOwner.ThinkFan;
    private string _activeProfileId = "balanced";
    private bool _failsafeArmed = true;
    private int _manualLevel = 2;

    public string DisplayName => "Simulator";

    public bool IsSimulated => true;

    public TelemetrySnapshot? Latest { get; private set; }

    public event EventHandler<TelemetrySnapshot>? TelemetryUpdated;

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_loop is not null)
            {
                return Task.CompletedTask;
            }

            _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _loop = RunAsync(_cts.Token);
        }

        return Task.CompletedTask;
    }

    private async Task RunAsync(CancellationToken token)
    {
        // Emit an initial frame immediately so the UI is never blank.
        Tick();
        Publish();

        try
        {
            while (await _timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                Tick();
                Publish();
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void Publish()
    {
        TelemetrySnapshot snap;
        lock (_gate)
        {
            snap = BuildSnapshot();
            Latest = snap;
        }

        TelemetryUpdated?.Invoke(this, snap);
    }

    private TelemetrySnapshot BuildSnapshot()
    {
        var profile = _profiles.FirstOrDefault(p => p.Id == _activeProfileId) ?? _profiles[0];
        return new TelemetrySnapshot(
            DateTimeOffset.Now,
            Math.Round(_cpuTempC, 1),
            Math.Round(_mainboardTempC, 1),
            Math.Round(_ssdTempC, 1),
            _fanRpm,
            _fanLevel,
            _mode,
            _owner,
            profile.Name,
            _failsafeArmed,
            FailsafeThresholdC);
    }

    /// <summary>Advance the simulation by one second.</summary>
    private void Tick()
    {
        lock (_gate)
        {
            _tick++;

            // Load: random walk toward a target that occasionally jumps (builds, compiles, idle).
            if (_tick % 27 == 0)
            {
                _loadTarget = NextLoadTarget();
            }

            _load += (_loadTarget - _load) * 0.12;
            _load = Math.Clamp(_load + (_random.NextDouble() - 0.5) * 0.03, 0.02, 1.0);

            // --- decide who drives the fan and at what level ---
            var desiredLevel = ResolveDesiredLevel();

            // Failsafe overrides everything.
            if (_failsafeArmed && _cpuTempC >= FailsafeThresholdC)
            {
                _owner = ControlOwner.Failsafe;
                desiredLevel = FanLevels.Max;
            }
            else if (_owner == ControlOwner.Failsafe)
            {
                // Hysteresis: only release the failsafe once we are back below the release point.
                if (_cpuTempC > FailsafeReleaseC)
                {
                    desiredLevel = FanLevels.Max;
                }
                else
                {
                    _owner = _mode == ControlMode.Bios ? ControlOwner.Bios : ControlOwner.ThinkFan;
                    desiredLevel = ResolveDesiredLevel();
                }
            }

            // Fan spools toward the commanded level; no instant jumps.
            if (desiredLevel > _fanLevel && _random.NextDouble() < 0.65)
            {
                _fanLevel++;
            }
            else if (desiredLevel < _fanLevel && _random.NextDouble() < 0.4)
            {
                _fanLevel--;
            }
            else if (desiredLevel == _fanLevel)
            {
                _fanLevel = desiredLevel;
            }

            _fanLevel = Math.Clamp(_fanLevel, FanLevels.Min, FanLevels.Max);

            // RPM is smoothed and jittered so the number looks like a real tachometer.
            var targetRpm = FanLevels.Rpm(_fanLevel);
            _rpmDisplay += (targetRpm - _rpmDisplay) * 0.5;
            _fanRpm = Math.Max(0, (int)Math.Round(_rpmDisplay + (_random.NextDouble() - 0.5) * 24));

            // --- thermal model ---
            // Heat in: load drives CPU above ambient. The gain is tuned so a sustained full-load
            // burst with the fan still at level 0 can exceed the 105 °C failsafe, while level 7
            // holds around 84 °C.
            var heatIn = (AmbientC + _load * 88.0 - _cpuTempC) * 0.10;

            // Heat out: convection scaled by airflow, plus a fixed baseline path.
            var airflow = 0.06 + (_fanRpm / 5000.0) * 0.42;
            var heatOut = (_cpuTempC - AmbientC) * airflow * 0.12;

            _cpuTempC += heatIn - heatOut + (_random.NextDouble() - 0.5) * 0.12;
            _cpuTempC = Math.Clamp(_cpuTempC, AmbientC, 112);

            // Board and SSD follow the CPU with more inertia.
            var boardTarget = AmbientC + 8 + (_cpuTempC - AmbientC) * 0.28;
            _mainboardTempC += (boardTarget - _mainboardTempC) * 0.05;

            var ssdTarget = AmbientC + 7 + (_cpuTempC - AmbientC) * 0.16;
            _ssdTempC += (ssdTarget - _ssdTempC) * 0.03;
        }
    }

    private double NextLoadTarget()
    {
        // Mostly light, sometimes a sustained burst.
        var roll = _random.NextDouble();
        return roll switch
        {
            < 0.45 => 0.10 + _random.NextDouble() * 0.12, // idle / browsing
            < 0.75 => 0.32 + _random.NextDouble() * 0.18, // moderate work
            < 0.93 => 0.58 + _random.NextDouble() * 0.16, // build / compile
            _ => 0.82 + _random.NextDouble() * 0.15,      // all-core burst
        };
    }

    private int ResolveDesiredLevel()
    {
        switch (_mode)
        {
            case ControlMode.Bios:
                _owner = ControlOwner.Bios;

                // The EC's own curve is more aggressive than ours at the low end.
                return _cpuTempC switch
                {
                    < 42 => 0,
                    < 48 => 1,
                    < 54 => 2,
                    < 60 => 3,
                    < 66 => 4,
                    < 72 => 5,
                    < 80 => 6,
                    _ => 7,
                };

            case ControlMode.Manual:
                _owner = ControlOwner.ThinkFan;
                return _manualLevel;

            default:
                _owner = ControlOwner.ThinkFan;
                var profile = _profiles.FirstOrDefault(p => p.Id == _activeProfileId) ?? _profiles[0];

                // Hysteresis so the fan doesn't chatter on level boundaries.
                var raw = profile.Curve.LevelAt(_cpuTempC);
                if (raw > _fanLevel)
                {
                    return raw;
                }

                // Step down only after a 2 °C margin.
                var withMargin = profile.Curve.LevelAt(_cpuTempC - 2.0);
                return Math.Min(_fanLevel, Math.Max(raw, withMargin));
        }
    }

    public Task SetModeAsync(ControlMode mode, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _mode = mode;
            if (mode == ControlMode.Bios)
            {
                _owner = ControlOwner.Bios;
            }
            else if (_owner == ControlOwner.Bios)
            {
                _owner = ControlOwner.ThinkFan;
            }
        }

        return Task.CompletedTask;
    }

    public Task SetManualLevelAsync(int level, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _manualLevel = Math.Clamp(level, FanLevels.Min, FanLevels.Max);
            _mode = ControlMode.Manual;
            _owner = ControlOwner.ThinkFan;
        }

        // Reflect the change on the next frame rather than waiting a full second.
        Publish();
        return Task.CompletedTask;
    }

    public Task ActivateProfileAsync(string profileId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_profiles.All(p => p.Id != profileId))
            {
                return Task.CompletedTask;
            }

            _activeProfileId = profileId;
            var profile = _profiles.First(p => p.Id == profileId);
            _mode = profile.PreferredMode;
            _owner = _mode == ControlMode.Bios ? ControlOwner.Bios : ControlOwner.ThinkFan;
        }

        Publish();
        return Task.CompletedTask;
    }

    public Task UpdateCurveAsync(string profileId, IReadOnlyList<CurvePoint> points, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var profile = _profiles.FirstOrDefault(p => p.Id == profileId);
            profile?.Curve.Replace(points.Select(p => p.Clone()));
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<FanProfile>> GetProfilesAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            IReadOnlyList<FanProfile> copy = _profiles.ToList();
            return Task.FromResult(copy);
        }
    }

    public Task<FanProfile> DuplicateProfileAsync(string profileId, string newName, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var source = _profiles.FirstOrDefault(p => p.Id == profileId) ?? _profiles[0];
            var id = $"custom-{Guid.NewGuid():N}"[..13];
            var copy = source.Duplicate(id, string.IsNullOrWhiteSpace(newName) ? $"{source.Name} copy" : newName);
            _profiles.Add(copy);
            return Task.FromResult(copy);
        }
    }

    public Task SetFailsafeArmedAsync(bool armed, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _failsafeArmed = armed;
            if (!armed && _owner == ControlOwner.Failsafe)
            {
                _owner = _mode == ControlMode.Bios ? ControlOwner.Bios : ControlOwner.ThinkFan;
            }
        }

        return Task.CompletedTask;
    }

    /// <summary>Test/demo hook: force a thermal excursion that trips the failsafe.</summary>
    public void ForceThermalSpike()
    {
        lock (_gate)
        {
            _loadTarget = 1.0;
            _cpuTempC = Math.Max(_cpuTempC, FailsafeThresholdC + 2);
        }
    }

    public async ValueTask DisposeAsync()
    {
        Task? loop;
        CancellationTokenSource? cts;
        lock (_gate)
        {
            loop = _loop;
            cts = _cts;
            _loop = null;
            _cts = null;
        }

        if (cts is not null)
        {
            await cts.CancelAsync().ConfigureAwait(false);
        }

        if (loop is not null)
        {
            try
            {
                await loop.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        cts?.Dispose();
        _timer.Dispose();
    }
}
