using ThinkFan.Core.Hardware;

namespace ThinkFan.WriteTest;

/// <summary>Which way the RPM is expected to move for a step.</summary>
public enum RpmDirection
{
    /// <summary>Not judged: the baseline is the BIOS curve, or the step is the hand-back.</summary>
    None,

    /// <summary>Expected to rise relative to the previous step.</summary>
    Up,

    /// <summary>Expected to fall relative to the previous step.</summary>
    Down,
}

/// <summary>Result of judging one step against the previous one.</summary>
/// <param name="Follows">True when the fan demonstrably obeyed; null when the step is not judged.</param>
/// <param name="Reason">Plain-language explanation, always filled in.</param>
public readonly record struct StepVerdict(bool? Follows, string Reason);

/// <summary>
/// The "did the fan actually follow?" rule, kept separate from the sampling loop so it can be
/// tested with hand-built sample lists.
/// </summary>
/// <remarks>
/// A step follows when the EC read back the requested level <em>and</em> the average RPM of the
/// step's last samples differs from the previous step's by at least
/// <see cref="WriteTestOptions.MinimumRpmDelta"/> in the expected direction. Averaging the tail
/// rather than comparing single samples is what stops one DTT-stolen sample from deciding the
/// verdict; the threshold is the SPEC's 300 RPM.
/// </remarks>
public static class StepVerdictLogic
{
    /// <summary>Average RPM of the last <paramref name="count"/> samples that produced a reading.</summary>
    public static int? AverageTailRpm(IReadOnlyList<WriteTestSample> samples, int count)
    {
        if (count <= 0 || samples.Count == 0) return null;

        var taken = new List<int>(count);
        for (var i = samples.Count - 1; i >= 0 && taken.Count < count; i--)
        {
            if (samples[i].Rpm is { } rpm && rpm >= 0) taken.Add(rpm);
        }

        return taken.Count == 0 ? null : (int)Math.Round(taken.Average());
    }

    /// <summary>
    /// Judges a step. <paramref name="previousAverageRpm"/> is the tail average of the step before
    /// it (or the start state for the first step).
    /// </summary>
    public static StepVerdict Evaluate(
        bool readBackMatched,
        RpmDirection direction,
        int? previousAverageRpm,
        int? currentAverageRpm,
        int minimumDelta)
    {
        if (!readBackMatched)
            return new StepVerdict(false, "the EC did not read back the requested level");

        if (direction == RpmDirection.None)
            return new StepVerdict(null, "no RPM direction is expected for this step");

        if (previousAverageRpm is null || currentAverageRpm is null)
            return new StepVerdict(null, "RPM was not readable on both steps, so the direction cannot be judged");

        var delta = currentAverageRpm.Value - previousAverageRpm.Value;

        var moved = direction == RpmDirection.Up
            ? delta >= minimumDelta
            : -delta >= minimumDelta;

        var wording = direction == RpmDirection.Up ? "rise" : "fall";

        return moved
            ? new StepVerdict(true, $"RPM {wording}s by {Math.Abs(delta)} (>= {minimumDelta}) as expected")
            : new StepVerdict(false, $"RPM needed to {wording} by {minimumDelta} but moved {delta:+#;-#;0}");
    }

    /// <summary>
    /// Turns the per-step results into the run's overall verdict text:
    /// "fan controllable", "not controllable", or "aborted: &lt;reason&gt;".
    /// </summary>
    public static string OverallVerdict(string? abortReason, bool handBackConfirmed, bool anyStepFollowed, bool allLevelStepsReadBack)
    {
        if (!string.IsNullOrEmpty(abortReason)) return $"aborted: {abortReason}";
        if (!handBackConfirmed) return "not controllable";
        if (!allLevelStepsReadBack) return "not controllable";
        return anyStepFollowed ? "fan controllable" : "not controllable";
    }
}
