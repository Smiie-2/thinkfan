using System.IO.Compression;
using System.Text.Json;
using ThinkFan.Core.Ec;
using Xunit;

namespace ThinkFan.WriteTest.Tests;

/// <summary>Report serialisation: the JSON round-trips, the zip contains it, and the shape is stable.</summary>
public sealed class ReportSerializationTests
{
    [Fact]
    public void A_full_run_report_round_trips_through_json()
    {
        var report = new WriteTestRig().Run();

        var json = ReportWriter.ToJson(report);
        var back = ReportWriter.FromJson(json);

        Assert.NotNull(back);
        Assert.Equal(report.OverallVerdict, back!.OverallVerdict);
        Assert.Equal(report.Transport, back.Transport);
        Assert.Equal(report.Machine.Model, back.Machine.Model);
        Assert.Equal(report.StartControl, back.StartControl);
        Assert.Equal(report.StartRpm, back.StartRpm);
        Assert.Equal(report.HandBackConfirmed, back.HandBackConfirmed);
        Assert.Equal(report.SingleFan, back.SingleFan);
        Assert.Equal(report.Steps.Count, back.Steps.Count);
        Assert.Equal(report.Summary, back.Summary);
        Assert.Equal(report.TransportErrors, back.TransportErrors);
    }

    [Fact]
    public void Steps_and_their_samples_survive_the_round_trip()
    {
        var report = new WriteTestRig().Run();

        var back = ReportWriter.FromJson(ReportWriter.ToJson(report))!;

        var originalLevel2 = report.Steps.Single(s => s.RequestedLevel == "Level2");
        var backLevel2 = back.Steps.Single(s => s.RequestedLevel == "Level2");

        Assert.Equal(originalLevel2.Kind, backLevel2.Kind);
        Assert.Equal(originalLevel2.RequestedLevelHex, backLevel2.RequestedLevelHex);
        Assert.Equal(originalLevel2.DurationSeconds, backLevel2.DurationSeconds);
        Assert.Equal(originalLevel2.WriteOk, backLevel2.WriteOk);
        Assert.Equal(originalLevel2.ReadBackControl, backLevel2.ReadBackControl);
        Assert.Equal(originalLevel2.ReadBackMatched, backLevel2.ReadBackMatched);
        Assert.Equal(originalLevel2.RpmMin, backLevel2.RpmMin);
        Assert.Equal(originalLevel2.RpmMax, backLevel2.RpmMax);
        Assert.Equal(originalLevel2.Follows, backLevel2.Follows);
        Assert.Equal(originalLevel2.VerdictReason, backLevel2.VerdictReason);

        Assert.Equal(originalLevel2.Samples.Count, backLevel2.Samples.Count);
        Assert.Equal(originalLevel2.Samples[0].Rpm, backLevel2.Samples[0].Rpm);
        Assert.Equal(originalLevel2.Samples[0].ControlHex, backLevel2.Samples[0].ControlHex);
        Assert.Equal(
            originalLevel2.Samples[0].TemperaturesC["0x78"],
            backLevel2.Samples[0].TemperaturesC["0x78"]);
    }

    [Fact]
    public void The_json_uses_the_documented_keys_and_stays_indented()
    {
        var report = new WriteTestRig().Run();
        var json = ReportWriter.ToJson(report);

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        Assert.Equal(1, root.GetProperty("FormatVersion").GetInt32());
        Assert.True(root.TryGetProperty("OverallVerdict", out _));
        Assert.True(root.TryGetProperty("Steps", out _));
        Assert.True(root.TryGetProperty("StartState", out _));
        Assert.True(root.TryGetProperty("HandBackConfirmed", out _));
        Assert.True(root.TryGetProperty("Machine", out var machine));
        Assert.True(machine.TryGetProperty("BiosVersion", out _));
        Assert.True(root.TryGetProperty("safetyEvents", out _));

        // Indented output has newlines; the zip is meant to be readable, not compact.
        Assert.Contains('\n', json);
    }

    [Fact]
    public void An_aborted_report_keeps_the_abort_reason_and_the_preflight_outcome()
    {
        var rig = new WriteTestRig(elevated: false);
        var report = rig.Run();

        var back = ReportWriter.FromJson(ReportWriter.ToJson(report))!;

        Assert.False(back.PreflightPassed);
        Assert.False(back.HandBackConfirmed);
        Assert.NotEmpty(back.PreflightFailures);
        Assert.StartsWith("aborted: preflight failed", back.OverallVerdict);
    }

    [Fact]
    public void Writing_the_report_produces_a_json_file_and_a_zip_that_contains_it()
    {
        var report = new WriteTestRig().Run();
        var directory = Path.Combine(Path.GetTempPath(), "thinkfan-writetest-" + Guid.NewGuid().ToString("N"));

        try
        {
            Directory.CreateDirectory(directory);

            var (jsonPath, zipPath) = ReportWriter.Write(report, directory);

            Assert.True(File.Exists(jsonPath));
            Assert.True(File.Exists(zipPath));
            Assert.Equal(ReportWriter.JsonFileName, Path.GetFileName(jsonPath));
            Assert.Equal(ReportWriter.ZipFileName, Path.GetFileName(zipPath));
            Assert.True(new FileInfo(jsonPath).Length > 0);

            using var archive = ZipFile.OpenRead(zipPath);
            var entry = Assert.Single(archive.Entries);
            Assert.Equal(ReportWriter.JsonFileName, entry.FullName);

            using var stream = entry.Open();
            using var reader = new StreamReader(stream);
            var zipped = reader.ReadToEnd();
            Assert.Equal(ReportWriter.ToJson(report), zipped);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Writing_the_report_twice_overwrites_both_files()
    {
        var directory = Path.Combine(Path.GetTempPath(), "thinkfan-writetest-" + Guid.NewGuid().ToString("N"));

        try
        {
            Directory.CreateDirectory(directory);

            var first = new WriteTestRig(elevated: false).Run();
            ReportWriter.Write(first, directory);

            var second = new WriteTestRig().Run();
            var (jsonPath, zipPath) = ReportWriter.Write(second, directory);

            var back = ReportWriter.FromJson(File.ReadAllText(jsonPath))!;
            Assert.Equal(second.OverallVerdict, back.OverallVerdict);

            using var archive = ZipFile.OpenRead(zipPath);
            Assert.Single(archive.Entries);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void The_report_names_every_step_with_its_own_verdict()
    {
        var report = new WriteTestRig().Run();

        Assert.Equal(3, report.Steps.Count);
        Assert.Equal(new[] { "Level2", "Level5", "BIOS hand-back" },
            report.Steps.Select(s => s.Name).ToArray());
        Assert.All(report.Steps, step => Assert.False(string.IsNullOrWhiteSpace(step.VerdictReason)));
        Assert.NotNull(report.StartState);
        Assert.Equal(FanLevel.Level2.Raw, report.Steps[0].ReadBackControl);
        Assert.Equal(FanLevel.Level5.Raw, report.Steps[1].ReadBackControl);
        Assert.Equal(FanLevel.BiosAuto.Raw, report.Steps[2].ReadBackControl);
    }
}
