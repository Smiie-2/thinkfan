using ThinkFan.Core.Curves;
using ThinkFan.Core.Ec;
using ThinkFan.Core.Profiles;
using Xunit;

namespace ThinkFan.Core.Tests;

/// <summary>
/// Curve engine tests: TPFC's hysteresis rule, the ramp smoother, and the validation rules on
/// <see cref="FanCurve"/>.
/// </summary>
public class CurveEngineTests
{
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(5);

    /// <summary>TPFanControl.ini's shipped Smart Mode 1 curve, hysteresis-free.</summary>
    private static FanCurve ShippedCurve() => new(new[]
    {
        new CurvePoint(50, FanLevel.Off),
        new CurvePoint(60, FanLevel.Level1),
        new CurvePoint(70, FanLevel.Level2),
        new CurvePoint(80, FanLevel.Level4),
        new CurvePoint(90, FanLevel.Level7),
    });

    [Fact]
    public void First_evaluation_applies_the_curve_target_without_ramping()
    {
        var engine = new CurveEngine(ShippedCurve());
        var decision = engine.Evaluate(85, TimeSpan.Zero);

        Assert.Equal(FanLevel.Level4, decision.Level);
        Assert.Equal(CurveDecisionReason.Initial, decision.Reason);
        Assert.True(decision.Changed);
    }

    [Fact]
    public void Below_the_first_step_the_fan_turns_off()
    {
        var engine = new CurveEngine(ShippedCurve());
        var decision = engine.Evaluate(35, TimeSpan.Zero);

        Assert.Equal(FanLevel.Off, decision.Level);
        Assert.Equal(CurveDecisionReason.Initial, decision.Reason);
    }

    [Fact]
    public void Steady_temperature_holds_the_level()
    {
        var engine = new CurveEngine(ShippedCurve());
        engine.Evaluate(72, TimeSpan.Zero);
        var decision = engine.Evaluate(73, Tick);

        Assert.Equal(FanLevel.Level2, decision.Level);
        Assert.Equal(CurveDecisionReason.Hold, decision.Reason);
        Assert.False(decision.Changed);
    }

    [Fact]
    public void Rising_into_a_step_honours_hyst_up()
    {
        var curve = new FanCurve(new[]
        {
            new CurvePoint(50, FanLevel.Off),
            new CurvePoint(80, FanLevel.Level4, hysteresisUpC: 5),
        });

        var engine = new CurveEngine(curve, new CurveEngineOptions
        {
            MinTimeBetweenChanges = TimeSpan.Zero,
            MaxStepPerEvaluation = 7,
        });

        engine.Evaluate(70, TimeSpan.Zero);                       // level 0

        // 82 °C is above the step but inside the 5 °C band: stay.
        var held = engine.Evaluate(82, Tick);
        Assert.Equal(FanLevel.Off, held.Level);
        Assert.Equal(CurveDecisionReason.Hysteresis, held.Reason);

        // 85 °C reaches temp + hystUp: switch up.
        var switched = engine.Evaluate(85, Tick);
        Assert.Equal(FanLevel.Level4, switched.Level);
        Assert.True(switched.Changed);
    }

    [Fact]
    public void Cooling_out_of_a_step_honours_hyst_down()
    {
        var curve = new FanCurve(new[]
        {
            new CurvePoint(50, FanLevel.Off),
            new CurvePoint(80, FanLevel.Level4, hysteresisDownC: 5),
        });

        var engine = new CurveEngine(curve, new CurveEngineOptions
        {
            MinTimeBetweenChanges = TimeSpan.Zero,
            MaxStepPerEvaluation = 7,
            RampDownOneStepAtATime = false,
        });

        engine.Evaluate(85, TimeSpan.Zero);                        // level 4

        // 78 °C is below the 80 °C step, but the band belongs to the step we would drop into:
        // the scan finds the 50 °C step and holds while temp > 50 - 5.
        var held = engine.Evaluate(78, Tick);
        Assert.Equal(FanLevel.Level4, held.Level);
        Assert.Equal(CurveDecisionReason.Hysteresis, held.Reason);
    }

    [Fact]
    public void Hysteresis_down_only_switches_at_the_lower_steps_temperature()
    {
        // This is TPFC's documented footgun (fancontrol/fanstuff.cpp:381-382, "DO NOT HAVE
        // HYSTERESIS OVERLAP WITH FAN TEMPS IN CONFIG"): the downward scan looks for a step at or
        // below the current temperature, so a big hystDown delays the switch to *that* step's
        // temperature minus its band, not to the current step's temperature.
        var curve = new FanCurve(new[]
        {
            new CurvePoint(50, FanLevel.Off),
            new CurvePoint(80, FanLevel.Level4, hysteresisDownC: 5),
        });

        var engine = new CurveEngine(curve, new CurveEngineOptions
        {
            MinTimeBetweenChanges = TimeSpan.Zero,
            RampDownOneStepAtATime = false,
            MaxStepPerEvaluation = 7,
        });

        engine.Evaluate(85, TimeSpan.Zero);

        Assert.Equal(FanLevel.Level4, engine.Evaluate(60, Tick).Level);   // 60 > 50 - 5: hold
        Assert.Equal(FanLevel.Off, engine.Evaluate(44, Tick * 2).Level);  // below 45: release
    }

    [Fact]
    public void Ramp_up_steps_towards_the_target_instead_of_jumping()
    {
        var engine = new CurveEngine(ShippedCurve(), new CurveEngineOptions
        {
            MaxStepPerEvaluation = 2,
            MinTimeBetweenChanges = TimeSpan.Zero,
        });

        engine.Evaluate(35, TimeSpan.Zero);             // level 0

        var first = engine.Evaluate(95, Tick);
        Assert.Equal(FanLevel.Level2, first.Level);
        Assert.Equal(CurveDecisionReason.Ramping, first.Reason);

        var second = engine.Evaluate(95, Tick * 2);
        Assert.Equal(FanLevel.Level4, second.Level);

        var third = engine.Evaluate(95, Tick * 3);
        Assert.Equal(FanLevel.Level6, third.Level);

        var fourth = engine.Evaluate(95, Tick * 4);
        Assert.Equal(FanLevel.Level7, fourth.Level);
        Assert.Equal(CurveDecisionReason.Steady, fourth.Reason);
    }

    [Fact]
    public void Ramp_down_moves_one_level_at_a_time()
    {
        var engine = new CurveEngine(ShippedCurve(), new CurveEngineOptions
        {
            MaxStepPerEvaluation = 7,
            RampDownOneStepAtATime = true,
            MinTimeBetweenChanges = TimeSpan.Zero,
        });

        engine.Evaluate(95, TimeSpan.Zero);             // level 7

        var first = engine.Evaluate(35, Tick);
        Assert.Equal(FanLevel.Level6, first.Level);

        var second = engine.Evaluate(35, Tick * 2);
        Assert.Equal(FanLevel.Level5, second.Level);
    }

    [Fact]
    public void Minimum_change_interval_delays_a_switch()
    {
        var engine = new CurveEngine(ShippedCurve(), new CurveEngineOptions
        {
            MaxStepPerEvaluation = 7,
            MinTimeBetweenChanges = TimeSpan.FromSeconds(10),
        });

        engine.Evaluate(95, TimeSpan.Zero);              // level 7 at t=0

        var tooSoon = engine.Evaluate(35, TimeSpan.FromSeconds(5));
        Assert.Equal(FanLevel.Level7, tooSoon.Level);
        Assert.Equal(CurveDecisionReason.RampDelay, tooSoon.Reason);

        var allowed = engine.Evaluate(35, TimeSpan.FromSeconds(11));
        Assert.Equal(FanLevel.Level6, allowed.Level);
    }

    [Fact]
    public void No_hysteresis_flapping_at_a_boundary()
    {
        var curve = new FanCurve(new[]
        {
            new CurvePoint(50, FanLevel.Off),
            new CurvePoint(70, FanLevel.Level3, hysteresisUpC: 2, hysteresisDownC: 2),
        });

        var engine = new CurveEngine(curve, new CurveEngineOptions
        {
            MinTimeBetweenChanges = TimeSpan.Zero,
            MaxStepPerEvaluation = 7,
        });

        engine.Evaluate(60, TimeSpan.Zero);                        // level 0

        // 71 °C reaches the step but stays inside the 2 °C up-band: no change.
        var banded = engine.Evaluate(71, Tick);
        Assert.Equal(FanLevel.Off, banded.Level);
        Assert.Equal(CurveDecisionReason.Hysteresis, banded.Reason);

        // 72 °C leaves the band: switch up once.
        Assert.Equal(FanLevel.Level3, engine.Evaluate(72, Tick * 2).Level);

        // Now jitter around the boundary: the fan must not flap.
        foreach (var temperature in new[] { 70.5, 68.5, 69.0, 67.0 })
        {
            var decision = engine.Evaluate(temperature, Tick * 3);
            Assert.False(decision.Changed, $"changed at {temperature} °C");
        }
    }

    [Fact]
    public void Profile_switch_keeps_the_current_level()
    {
        var engine = new CurveEngine(ProfileLibrary.Balanced.ToCurve());
        engine.Evaluate(65, TimeSpan.Zero);

        var before = engine.CurrentLevel;
        engine.SetCurve(ProfileLibrary.Performance.ToCurve());

        Assert.Equal(before, engine.CurrentLevel);
    }

    [Fact]
    public void Reset_makes_the_next_evaluation_initial()
    {
        var engine = new CurveEngine(ShippedCurve());
        engine.Evaluate(95, TimeSpan.Zero);
        engine.Reset();

        var decision = engine.Evaluate(35, Tick);
        Assert.Equal(CurveDecisionReason.Initial, decision.Reason);
        Assert.Equal(FanLevel.Off, decision.Level);
    }

    [Fact]
    public void Curve_rejects_unsorted_non_monotonic_or_out_of_range_points()
    {
        Assert.Throws<CurveValidationException>(() => new FanCurve(Array.Empty<CurvePoint>()));
        Assert.Throws<CurveValidationException>(() => new FanCurve(new[]
        {
            new CurvePoint(70, FanLevel.Level2),
            new CurvePoint(60, FanLevel.Level3),
        }));
        Assert.Throws<CurveValidationException>(() => new FanCurve(new[]
        {
            new CurvePoint(60, FanLevel.Level4),
            new CurvePoint(70, FanLevel.Level2),
        }));
        Assert.Throws<CurveValidationException>(() => new FanCurve(new[]
        {
            new CurvePoint(-5, FanLevel.Off),
        }));
        Assert.Throws<CurveValidationException>(() => new FanCurve(new[]
        {
            new CurvePoint(80, FanLevel.BiosAuto),
        }));
    }

    [Fact]
    public void Curve_points_are_sorted_on_construction()
    {
        var curve = new FanCurve(new[]
        {
            new CurvePoint(90, FanLevel.Level7),
            new CurvePoint(50, FanLevel.Off),
            new CurvePoint(70, FanLevel.Level2),
        });

        Assert.Equal(new[] { 50.0, 70, 90 }, curve.Points.Select(p => p.TemperatureC));
        Assert.Equal(FanLevel.Level7, curve.MaxLevel);
    }

    [Fact]
    public void LevelFor_picks_the_hottest_step_at_or_below_the_temperature()
    {
        var curve = ShippedCurve();

        Assert.Equal(FanLevel.Off, curve.LevelFor(49.9));
        Assert.Equal(FanLevel.Off, curve.LevelFor(50));
        Assert.Equal(FanLevel.Level1, curve.LevelFor(65));
        Assert.Equal(FanLevel.Level7, curve.LevelFor(200));
    }

    [Fact]
    public void Profile_validation_rejects_points_outside_floor_and_ceiling()
    {
        var profile = new FanProfile
        {
            Id = "bad",
            DisplayName = "Bad",
            Floor = FanLevel.Level2,
            Points = new[] { new CurvePoint(50, FanLevel.Off) },
        };

        Assert.Throws<CurveValidationException>(profile.Validate);
    }

    [Fact]
    public void Built_in_profiles_are_valid_and_ordered_silent_balanced_performance()
    {
        foreach (var profile in ProfileLibrary.BuiltIn) profile.Validate();

        Assert.Equal(new[] { "silent", "balanced", "performance" }, ProfileLibrary.BuiltIn.Select(p => p.Id));
        Assert.True(ProfileLibrary.Silent.ToCurve().Points.Count >= 5);
        Assert.Equal(FanLevel.Level1, ProfileLibrary.Performance.Floor);
    }

    [Fact]
    public void Performance_is_louder_than_silent_at_the_same_temperature()
    {
        var silent = ProfileLibrary.Silent.ToCurve();
        var performance = ProfileLibrary.Performance.ToCurve();

        foreach (var temperature in new[] { 45.0, 60, 70, 80 })
            Assert.True(performance.LevelFor(temperature) >= silent.LevelFor(temperature),
                $"performance should not be quieter than silent at {temperature} °C");
    }
}
