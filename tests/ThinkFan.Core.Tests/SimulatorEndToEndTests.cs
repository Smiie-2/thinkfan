using System.Text.Json;
using ThinkFan.Core.Control;
using ThinkFan.Core.Ec;
using ThinkFan.Core.Hardware;
using ThinkFan.Core.Profiles;
using ThinkFan.Core.Safety;
using ThinkFan.Core.Simulation;
using Xunit;

namespace ThinkFan.Core.Tests;

/// <summary>
/// End-to-end tests: the real control loop (<see cref="FanController"/> + <see cref="SafetyController"/>
/// + <see cref="CurveEngine"/>) driving <see cref="ThermalPlant"/> through the simulated EC for
/// hours of simulated time.
/// </summary>
public class SimulatorEndToEndTests
{
    private const int CycleSeconds = 5;

    private sealed class Harness : IDisposable
    {
        private TimeSpan _now = TimeSpan.Zero;

        public Harness(
            FanProfile? profile = null,
            SimulatedEcOptions? ecuOptions = null,
            Action<FanControllerOptions>? controllerOptions = null,
            FanMode initialMode = FanMode.Smart)
        {
            Ecu = new SimulatedEc(ecuOptions ?? new SimulatedEcOptions { DttOverrideInterval = TimeSpan.FromSeconds(6) });
            Transport = new FakeEcTransport(Ecu, TestRig.FastOptions());
            Transport.Open();

            var fanOptions = TestRig.FastFanOptions();
            Fan = new ThinkPadFan(Transport, fanOptions);

            var options = new FanControllerOptions
            {
                CurveOptions = new Curves.CurveEngineOptions
                {
                    MinTimeBetweenChanges = TimeSpan.Zero,
                    MaxStepPerEvaluation = 3,
                },
                SafetyOptions = new SafetyOptions
                {
                    Clock = () => _now,
                    HeartbeatTimeout = TimeSpan.FromSeconds(120),
                    WatchdogInterval = TimeSpan.FromSeconds(3),
                },
            };

            controllerOptions?.Invoke(options);

            Controller = new FanController(Fan, profile ?? ProfileLibrary.Balanced, options);
            Controller.SetMode(initialMode);
        }

        /// <summary>The register value as it stands right now (a cycle's Snapshot is pre-write).</summary>
        public FanLevel Control => Fan.ReadControl();

        public SimulatedEc Ecu { get; }

        public FakeEcTransport Transport { get; }

        public ThinkPadFan Fan { get; }

        public FanController Controller { get; }

        public TimeSpan Now => _now;

        public void SetLoad(int percent) => Ecu.Plant.CpuLoadPercent = percent;

        /// <summary>Runs <paramref name="cycles"/> control cycles of 5 s each, plus watchdog ticks.</summary>
        public List<ControlCycleResult> Run(int cycles, double? temperatureOverride = null)
        {
            var results = new List<ControlCycleResult>(cycles);

            for (var i = 0; i < cycles; i++)
            {
                var result = Controller.RunCycle(_now, temperatureOverride);
                results.Add(result);

                Controller.Safety.Heartbeat();

                for (var tick = 0; tick < CycleSeconds; tick++)
                {
                    _now += TimeSpan.FromSeconds(1);
                    Ecu.Advance(TimeSpan.FromSeconds(1));
                    Controller.Tick();
                }
            }

            return results;
        }

        public void Dispose()
        {
            Controller.HandBack();
            Fan.Dispose();
        }
    }

    [Fact]
    public void Idle_machine_keeps_the_fan_stopped_or_nearly_so()
    {
        using var harness = new Harness();
        harness.SetLoad(0);

        var results = harness.Run(120);         // 10 simulated minutes

        Assert.All(results, r => Assert.True(r.Ok, r.Error?.Message));
        Assert.All(results, r => Assert.True(r.Snapshot!.MaxTemperature < 55,
            $"idle temperature crept to {r.Snapshot.MaxTemperature} °C"));

        // Balanced turns the fan off below 50 °C, so the register must never sit at a high level.
        Assert.True(harness.Control.Index <= 1, $"idle fan level {harness.Control}");
        Assert.All(results, r => Assert.True(r.Snapshot!.Control.Index <= 1 || r.Snapshot.Control.IsBiosAuto,
            $"idle fan level {r.Snapshot.Control}"));
    }

    [Fact]
    public void Sustained_full_load_raises_the_fan_and_holds_the_temperature_below_the_failsafe()
    {
        using var harness = new Harness();
        harness.SetLoad(100);

        var results = harness.Run(360);         // 30 simulated minutes at 100 %

        Assert.All(results, r => Assert.True(r.Ok, r.Error?.Message));

        var final = results[^1];
        var peakLevel = results.Max(r => r.Snapshot!.Control.Index);

        Assert.True(peakLevel >= 4, $"fan never spun up under full load (peak level {peakLevel})");

        // The whole point of the loop: never reach the 90 °C failsafe under sustained full load.
        Assert.True(final.Snapshot!.MaxTemperature < 90,
            $"temperature reached {final.Snapshot.MaxTemperature} °C");
        Assert.False(harness.Controller.Safety.IsFailsafeEngaged);
    }

    [Fact]
    public void Fan_speed_follows_the_level()
    {
        using var harness = new Harness(ecuOptions: new SimulatedEcOptions { DttOverrideInterval = null });
        harness.SetLoad(0);
        harness.Run(20);

        var idleRpm = harness.Ecu.Rpm;

        harness.Controller.SetProfile(ProfileLibrary.Performance);
        harness.SetLoad(100);
        harness.Run(120);

        var loadRpm = harness.Ecu.Rpm;

        Assert.True(idleRpm < 2000, $"idle rpm {idleRpm:0}");
        Assert.True(loadRpm > idleRpm + 1500, $"rpm {idleRpm:0} -> {loadRpm:0}");
    }

    [Fact]
    public void Dtt_override_is_detected_and_the_level_is_reasserted()
    {
        // DTT steals the fan every 6 s; the watchdog interval is 3 s.
        using var harness = new Harness(ecuOptions: new SimulatedEcOptions
        {
            DttOverrideInterval = TimeSpan.FromSeconds(6),
        });

        harness.SetLoad(100);
        harness.Run(240);

        Assert.True(harness.Ecu.DttOverrideCount > 20, $"DTT only fired {harness.Ecu.DttOverrideCount} times");
        Assert.Contains(harness.Controller.Safety.Events, e => e.Kind == "level-overridden");

        // After a cycle the controller must have won the register back.
        harness.Controller.RunCycle(harness.Now);
        Assert.False(harness.Control.IsBiosAuto, $"register left at {harness.Control}");
    }

    [Fact]
    public void Ninety_degree_stress_forces_maximum_then_releases_on_cooldown()
    {
        using var harness = new Harness(ecuOptions: new SimulatedEcOptions { DttOverrideInterval = null });

        // Hold the plant above the failsafe by feeding a synthetic hot temperature.
        harness.Controller.RunCycle(TimeSpan.Zero, temperatureOverride: 92);
        Assert.Equal(FanLevel.Level7, harness.Control);
        Assert.True(harness.Controller.Safety.IsFailsafeEngaged);

        // Still hot: stays at maximum even if the curve would ask for less.
        harness.Controller.RunCycle(harness.Now, temperatureOverride: 88);
        Assert.Equal(FanLevel.Level7, harness.Control);

        // Cooled below the release threshold: the failsafe lets go. The safety controller drops the
        // fan to BIOS auto as its safe state, then the Smart mode curve re-takes it in the same cycle.
        harness.Controller.RunCycle(harness.Now, temperatureOverride: 60);
        Assert.False(harness.Controller.Safety.IsFailsafeEngaged);
        Assert.Contains(harness.Controller.Safety.Events, e => e.Kind == "failsafe-release");
        Assert.True(harness.Control.Index <= 1, $"expected the curve's low level, register says {harness.Control}");

        // And the curve keeps it there.
        var resumed = harness.Controller.RunCycle(harness.Now, temperatureOverride: 62);
        Assert.False(resumed.Snapshot!.BiosOwnsFan);
        Assert.True(harness.Control.Index <= 2, $"expected a low level, got {harness.Control}");
    }

    [Fact]
    public void Bios_mode_writes_0x80_and_never_touches_a_level()
    {
        using var harness = new Harness();

        harness.Controller.SetMode(FanMode.Bios);
        var results = harness.Run(60);

        Assert.All(results, r => Assert.Equal(FanLevel.BiosAuto, r.Snapshot!.Control));
        Assert.All(results, r => Assert.DoesNotContain(
            harness.Transport.WriteLog.Where(w => w.Register == EcRegisters.FanControl),
            w => w.Value != 0x80));
    }

    [Fact]
    public void Bios_mode_restores_0x80_after_dtt_steals_the_register()
    {
        // DTT writes 0x80 too, so make it write a level instead to prove the re-assert logic.
        using var harness = new Harness(ecuOptions: new SimulatedEcOptions
        {
            DttOverrideInterval = TimeSpan.FromSeconds(3),
            DttOverrideValue = 0x03,
        });

        harness.Controller.SetMode(FanMode.Bios);

        var afterOverride = harness.Controller.RunCycle(harness.Now);

        Assert.True(afterOverride.Snapshot!.BiosOwnsFan);
        Assert.Equal(0x80, harness.Ecu.Read(EcRegisters.FanControl));
    }

    [Fact]
    public void Manual_mode_holds_the_fixed_level()
    {
        using var harness = new Harness(ecuOptions: new SimulatedEcOptions { DttOverrideInterval = null });

        harness.Controller.ManualLevel = FanLevel.Level5;
        harness.Controller.SetMode(FanMode.Manual);

        var results = harness.Run(60);          // idle, so the curve would keep the fan off

        Assert.All(results, r => Assert.True(r.Ok));
        Assert.All(results, r => Assert.Equal(FanLevel.Level5, r.Snapshot!.Control));
    }

    [Fact]
    public void Manual_mode_falls_back_to_smart_above_the_exit_temperature()
    {
        using var harness = new Harness(ecuOptions: new SimulatedEcOptions { DttOverrideInterval = null });

        harness.Controller.SetMode(FanMode.Manual);
        harness.Controller.ManualLevel = FanLevel.Level1;

        var hot = harness.Controller.RunCycle(TimeSpan.Zero, temperatureOverride: 85);

        // TPFanControl's ManModeExit (default 80 °C) leaves manual mode at high temperature.
        Assert.Equal(FanMode.Smart, harness.Controller.Mode);
        Assert.NotEqual(FanLevel.Level1, hot.Snapshot!.Control);
    }

    [Fact]
    public void Profile_switch_changes_the_level_at_the_same_temperature()
    {
        using var harness = new Harness(ecuOptions: new SimulatedEcOptions { DttOverrideInterval = null });

        harness.Controller.SetMode(FanMode.Smart);
        harness.Controller.SetProfile(ProfileLibrary.Silent);
        harness.Controller.RunCycle(TimeSpan.Zero, temperatureOverride: 66);

        harness.Controller.SetProfile(ProfileLibrary.Performance);
        harness.Controller.RunCycle(harness.Now + TimeSpan.FromSeconds(5), temperatureOverride: 66);

        Assert.True(harness.Control > FanLevel.Off,
            $"performance at 66 °C should run the fan, register says {harness.Control}");
    }

    [Fact]
    public void Ec_read_failure_is_reported_not_swallowed_and_the_loop_recovers()
    {
        using var harness = new Harness();
        harness.SetLoad(60);
        harness.Run(20);

        harness.Transport.FailNextReads(1);
        var failed = harness.Controller.RunCycle(harness.Now);

        Assert.False(failed.Ok);
        Assert.Null(failed.Snapshot);
        Assert.IsAssignableFrom<EcTransportException>(failed.Error);

        var recovered = harness.Controller.RunCycle(harness.Now);
        Assert.True(recovered.Ok);
        Assert.NotNull(recovered.Snapshot);
    }

    [Fact]
    public void Handing_back_on_dispose_writes_the_bios_level()
    {
        var harness = new Harness(ecuOptions: new SimulatedEcOptions { DttOverrideInterval = null });
        harness.SetLoad(100);
        harness.Run(60);

        Assert.NotEqual(0x80, harness.Ecu.Read(EcRegisters.FanControl));

        harness.Dispose();

        Assert.Equal(0x80, harness.Ecu.Read(EcRegisters.FanControl));
    }

    [Fact]
    public void Cycle_writes_never_exceed_the_profile_ceiling()
    {
        using var harness = new Harness(ecuOptions: new SimulatedEcOptions { DttOverrideInterval = null });

        // A custom profile whose ceiling is 4 must never produce a 5..7 even at extreme temperature.
        var capped = ProfileLibrary.CreateCustom("capped", "Capped", new[]
        {
            new Curves.CurvePoint(50, FanLevel.Off),
            new Curves.CurvePoint(65, FanLevel.Level2),
            new Curves.CurvePoint(85, FanLevel.Level4),
        }) with { Ceiling = FanLevel.Level4 };

        harness.Controller.SetProfile(capped);

        // Stay under the 90 °C failsafe, which intentionally overrides the profile ceiling.
        var results = harness.Run(60, temperatureOverride: 86);

        Assert.All(results, r => Assert.True(r.Snapshot!.Control.Index <= 4 || r.Snapshot.Control.IsBiosAuto,
            $"level {r.Snapshot.Control} exceeds the profile ceiling"));
        Assert.True(harness.Control.Index <= 4, $"final level {harness.Control}");
    }

    [Fact]
    public void Settings_round_trip_through_json_with_custom_profiles()
    {
        var settings = new ThinkFanSettings
        {
            Mode = FanMode.Smart,
            ActiveProfileId = "my-curve",
            ManualLevel = FanLevel.Level2,
            CustomProfiles = new List<FanProfile>
            {
                ProfileLibrary.CreateCustom("my-curve", "My curve", new[]
                {
                    new Curves.CurvePoint(45, FanLevel.Off),
                    new Curves.CurvePoint(65, FanLevel.Level2),
                    new Curves.CurvePoint(85, FanLevel.Level6),
                }),
            },
        };

        var json = settings.ToJson();
        var restored = ThinkFanSettings.FromJson(json);

        Assert.NotNull(restored);
        Assert.Equal(FanMode.Smart, restored!.Mode);
        Assert.Equal("my-curve", restored.ActiveProfileId);
        Assert.Equal(FanLevel.Level2, restored.ManualLevel);
        Assert.Single(restored.CustomProfiles);

        var profile = restored.ActiveProfile();
        Assert.Equal("My curve", profile.DisplayName);
        Assert.Equal(FanLevel.Level6, profile.ToCurve().MaxLevel);
    }

    [Fact]
    public void Settings_json_writes_levels_as_tpfc_numbers()
    {
        var settings = new ThinkFanSettings { ManualLevel = FanLevel.Level7 };
        var json = settings.ToJson();

        using var document = JsonDocument.Parse(json);
        var manual = document.RootElement.GetProperty("manualLevel");

        // Numeric, not the enum/record name: this is what TPFanControl.ini uses too.
        Assert.Equal(JsonValueKind.Number, manual.ValueKind);
        Assert.Equal(7, manual.GetInt32());
    }

    [Fact]
    public void Malformed_settings_json_returns_null_instead_of_throwing()
    {
        Assert.Null(ThinkFanSettings.FromJson("{ not json"));
    }

    [Fact]
    public void Built_in_profile_ids_cannot_be_shadowed_by_custom_profiles()
    {
        var settings = new ThinkFanSettings
        {
            CustomProfiles = new List<FanProfile>
            {
                ProfileLibrary.CreateCustom("silent", "Fake silent", new[]
                {
                    new Curves.CurvePoint(40, FanLevel.Level7),
                }),
            },
        };

        var silent = settings.AllProfiles().Single(p => p.Id == "silent");
        Assert.True(silent.IsBuiltIn);
    }

    [Fact]
    public void Thermal_model_reaches_steady_state_and_cools_when_load_stops()
    {
        var growth = new ThermalPlant { CpuLoadPercent = 100 };
        for (var i = 0; i < 600; i++) growth.Advance(TimeSpan.FromSeconds(1), EcRegisters.FanControlBiosBit);
        var hot = growth.CpuTemperatureC;

        growth.CpuLoadPercent = 0;
        for (var i = 0; i < 600; i++) growth.Advance(TimeSpan.FromSeconds(1), EcRegisters.FanControlBiosBit);

        Assert.True(hot > 55, $"plant only reached {hot:0.#} °C under full load");
        Assert.True(growth.CpuTemperatureC < hot - 5, $"plant did not cool ({hot:0.#} -> {growth.CpuTemperatureC:0.#})");
    }
}
