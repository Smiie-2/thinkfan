using Xunit;

namespace ThinkFan.WriteTest.Tests;

/// <summary>
/// The "follows / doesn't follow" rule, exercised directly so every boundary is pinned without
/// having to build a report around it.
/// </summary>
public sealed class StepVerdictLogicTests
{
    private static WriteTestSample Sample(int index, int? rpm) => new(
        index, index, DateTimeOffset.UnixEpoch, "Level2", "0x02", rpm,
        new Dictionary<string, int?>(), Array.Empty<string>());

    [Fact]
    public void Up_is_followed_when_the_tail_average_rises_by_at_least_the_threshold()
    {
        var verdict = StepVerdictLogic.Evaluate(
            readBackMatched: true, RpmDirection.Up, previousAverageRpm: 2000, currentAverageRpm: 2300, minimumDelta: 300);

        Assert.True(verdict.Follows);
        Assert.Contains("rise", verdict.Reason);
    }

    [Fact]
    public void Up_is_not_followed_at_one_rpm_below_the_threshold()
    {
        var verdict = StepVerdictLogic.Evaluate(
            readBackMatched: true, RpmDirection.Up, previousAverageRpm: 2000, currentAverageRpm: 2299, minimumDelta: 300);

        Assert.False(verdict.Follows);
        Assert.Contains("needed to rise", verdict.Reason);
    }

    [Fact]
    public void A_rise_past_the_threshold_is_followed_regardless_of_how_much_higher()
    {
        var verdict = StepVerdictLogic.Evaluate(true, RpmDirection.Up, 2000, 5100, 300);
        Assert.True(verdict.Follows);
    }

    [Fact]
    public void Up_is_not_followed_when_rpm_falls()
    {
        var verdict = StepVerdictLogic.Evaluate(true, RpmDirection.Up, 3800, 2000, 300);
        Assert.False(verdict.Follows);
    }

    [Fact]
    public void Down_is_followed_when_the_tail_average_falls_by_at_least_the_threshold()
    {
        var verdict = StepVerdictLogic.Evaluate(true, RpmDirection.Down, 3800, 3500, 300);
        Assert.True(verdict.Follows);
        Assert.Contains("fall", verdict.Reason);
    }

    [Fact]
    public void Down_is_not_followed_when_rpm_rises()
    {
        var verdict = StepVerdictLogic.Evaluate(true, RpmDirection.Down, 2000, 3800, 300);
        Assert.False(verdict.Follows);
    }

    [Fact]
    public void A_read_back_mismatch_is_never_judged_as_following_even_if_rpm_moved()
    {
        var verdict = StepVerdictLogic.Evaluate(false, RpmDirection.Up, 2000, 5000, 300);

        Assert.False(verdict.Follows);
        Assert.Contains("did not read back", verdict.Reason);
    }

    [Fact]
    public void A_step_with_no_expected_direction_is_not_judged()
    {
        var verdict = StepVerdictLogic.Evaluate(true, RpmDirection.None, 2000, 9000, 300);

        Assert.Null(verdict.Follows);
        Assert.Contains("no RPM direction", verdict.Reason);
    }

    [Fact]
    public void An_unreadable_rpm_on_either_side_is_not_judged()
    {
        Assert.Null(StepVerdictLogic.Evaluate(true, RpmDirection.Up, null, 3000, 300).Follows);
        Assert.Null(StepVerdictLogic.Evaluate(true, RpmDirection.Up, 2000, null, 300).Follows);
    }

    [Fact]
    public void Tail_average_uses_the_last_samples_only()
    {
        var samples = new[]
        {
            Sample(1, 1000), Sample(2, 1200), Sample(3, 2000),
            Sample(4, 2000), Sample(5, 2000), Sample(6, 2000), Sample(7, 2000), Sample(8, 2000),
        };

        // The last five are all 2000; the early 1000/1200 must not drag the average down.
        Assert.Equal(2000, StepVerdictLogic.AverageTailRpm(samples, 5));
    }

    [Fact]
    public void Tail_average_skips_unreadable_samples()
    {
        // Unreadable samples do not consume a slot: the "last 3" readable ones are 1900, 2100, 1000.
        var samples = new[]
        {
            Sample(1, 1000), Sample(2, null), Sample(3, 2100), Sample(4, null), Sample(5, 1900),
        };

        Assert.Equal(1667, StepVerdictLogic.AverageTailRpm(samples, 3));

        // With a slice that excludes the early 1000 the average is the pair 2100/1900.
        var tailOnly = new[] { Sample(1, null), Sample(2, 2100), Sample(3, null), Sample(4, 1900) };
        Assert.Equal(2000, StepVerdictLogic.AverageTailRpm(tailOnly, 2));
    }

    [Fact]
    public void Tail_average_is_null_when_nothing_was_readable()
    {
        var samples = new[] { Sample(1, null), Sample(2, null) };

        Assert.Null(StepVerdictLogic.AverageTailRpm(samples, 5));
    }

    [Fact]
    public void Tail_average_of_an_empty_list_is_null()
    {
        Assert.Null(StepVerdictLogic.AverageTailRpm(Array.Empty<WriteTestSample>(), 5));
    }

    [Theory]
    [InlineData(null, true, true, true, "fan controllable")]
    [InlineData(null, true, true, false, "not controllable")]
    [InlineData(null, true, false, true, "not controllable")]
    [InlineData(null, false, true, true, "not controllable")]
    [InlineData("too hot", true, true, true, "aborted: too hot")]
    [InlineData("too hot", false, false, false, "aborted: too hot")]
    public void Overall_verdict_maps_every_outcome(
        string? abortReason,
        bool handBackConfirmed,
        bool anyStepFollowed,
        bool allLevelStepsReadBack,
        string expected)
    {
        Assert.Equal(expected,
            StepVerdictLogic.OverallVerdict(abortReason, handBackConfirmed, anyStepFollowed, allLevelStepsReadBack));
    }
}
