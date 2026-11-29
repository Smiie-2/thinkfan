using ThinkFan.Core.Ec;
using ThinkFan.Core.Simulation;
using Xunit;

namespace ThinkFan.WriteTest.Tests;

/// <summary>
/// Preflight refusals: elevation, a competing TPFanControl, an unreachable transport, and a hot
/// machine. Every one of them must abort before a single register write.
/// </summary>
public sealed class PreflightTests
{
    [Fact]
    public void Not_elevated_refuses_and_never_writes()
    {
        var rig = new WriteTestRig(elevated: false);

        var report = rig.Run();

        Assert.False(report.PreflightPassed);
        Assert.Contains(report.PreflightFailures, f => f.Contains("elevated", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(rig.Transport.WriteLog);
        Assert.Equal(0, rig.Confirmation.CallCount);
        Assert.StartsWith("aborted: preflight failed", report.OverallVerdict);
    }

    [Fact]
    public void Competing_tpfancontrol_process_refuses_by_name_and_never_writes()
    {
        var rig = new WriteTestRig(competingProcesses: new[] { "TPFanControl 2.3.3" });

        var report = rig.Run();

        Assert.False(report.PreflightPassed);
        Assert.Contains(report.PreflightFailures, f => f.Contains("TPFanControl 2.3.3"));
        Assert.Contains("Close it", string.Join(" ", report.PreflightFailures));
        Assert.Empty(rig.Transport.WriteLog);
        Assert.StartsWith("aborted: preflight failed", report.OverallVerdict);
    }

    [Fact]
    public void Competing_process_match_is_case_insensitive_and_only_the_prefix_matters()
    {
        var rig = new WriteTestRig(competingProcesses: new[] { "tpfancontrol_v2", "Notepad", "TPFanControl2" });

        var report = rig.Run();

        Assert.Contains(report.PreflightFailures, f => f.Contains("tpfancontrol_v2"));
        Assert.DoesNotContain(report.PreflightFailures, f => f.Contains("Notepad"));
        Assert.Empty(rig.Transport.WriteLog);
    }

    [Fact]
    public void Hot_machine_at_the_threshold_refuses_and_never_writes()
    {
        // 70 °C is the preflight ceiling: >= 70 must refuse.
        var rig = new WriteTestRig(HotEcu(70));

        var report = rig.Run();

        Assert.False(report.PreflightPassed);
        Assert.Contains(report.PreflightFailures, f => f.Contains("too hot") && f.Contains("70"));
        Assert.Empty(rig.Transport.WriteLog);
        Assert.StartsWith("aborted: preflight failed", report.OverallVerdict);
    }

    [Fact]
    public void Machine_one_degree_below_the_threshold_is_accepted()
    {
        var rig = new WriteTestRig(HotEcu(69));

        var report = rig.Run();

        Assert.True(report.PreflightPassed, string.Join(" | ", report.PreflightFailures));
        Assert.NotEmpty(rig.Transport.WriteLog);
    }

    [Fact]
    public void Preflight_temperature_gate_reads_0x78_to_0x7C_and_ignores_absent_and_out_of_range_values()
    {
        // 0x7C = 71 °C (must trip), 0x7B = 200 (out of range, ignored), 0x7D..0x7F are outside the
        // gate entirely and are left absent by the simulator.
        var rig = new WriteTestRig();
        rig.Ecu.Write(0x78, 40);
        rig.Ecu.Write(0x7B, 200);
        rig.Ecu.Write(0x7C, 71);

        var report = rig.Run();

        Assert.False(report.PreflightPassed);
        Assert.Contains(report.PreflightFailures, f => f.Contains("71"));
        Assert.Empty(rig.Transport.WriteLog);
    }

    [Fact]
    public void Preflight_ignores_a_hot_sensor_outside_the_gated_six_registers()
    {
        // 0x7D, 0x7E and 0x7F are not part of the 0x78..0x7C gate, so a hot 0x7F must not refuse.
        var rig = new WriteTestRig();
        rig.Ecu.Write(0x78, 40);
        rig.Ecu.Write(0x7F, 110);

        var report = rig.Run();

        Assert.True(report.PreflightPassed, string.Join(" | ", report.PreflightFailures));
        Assert.NotEmpty(rig.Transport.WriteLog);
    }

    [Fact]
    public void Absent_transport_refuses_with_a_clear_message()
    {
        var transport = new FakeEcTransport { FailAllReads = true };
        var runner = new WriteTestRunner(
            new[] { new WriteTestTransportCandidate("broken", () => transport) },
            new WriteTestOptions { AssumeYes = true },
            new FakeWriteTestClock(new SimulatedEc()),
            new StubElevation(true),
            new StubProcessLister(Array.Empty<string>()),
            new StubMachineInfo(),
            new StubConfirmation(true));

        var report = runner.Run();

        Assert.False(report.PreflightPassed);
        Assert.Contains(report.PreflightFailures, f => f.Contains("Could not open the EC transport"));
        Assert.Contains(report.TransportErrors, e => e.StartsWith("broken:"));
        Assert.False(report.HandBackConfirmed);
    }

    [Fact]
    public void Transport_falls_back_to_the_second_candidate_in_order()
    {
        var broken = new FakeEcTransport { FailAllReads = true };
        var working = new FakeEcTransport(new SimulatedEc(new SimulatedEcOptions
        {
            DttOverrideInterval = null,
            IdleTemperatureC = 40,
        }));

        var runner = new WriteTestRunner(
            new[]
            {
                new WriteTestTransportCandidate("first", () => broken),
                new WriteTestTransportCandidate("second", () => working),
            },
            new WriteTestOptions { AssumeYes = true, LevelSeconds = 3, HandBackSeconds = 2 },
            new FakeWriteTestClock(new SimulatedEc()),
            new StubElevation(true),
            new StubProcessLister(Array.Empty<string>()),
            new StubMachineInfo(),
            new StubConfirmation(true));

        var report = runner.Run();

        Assert.True(report.PreflightPassed);
        Assert.Equal("FakeEc", report.Transport);
        Assert.Single(report.TransportErrors);
        Assert.StartsWith("first:", report.TransportErrors[0]);
        Assert.NotEmpty(working.WriteLog);
        Assert.Empty(broken.WriteLog);
    }

    [Fact]
    public void Declining_the_confirmation_writes_nothing_and_says_so()
    {
        var rig = new WriteTestRig(confirm: false, configure: o => o with { AssumeYes = false });

        var report = rig.Run();

        Assert.Equal(1, rig.Confirmation.CallCount);
        Assert.Contains("declined", report.OverallVerdict, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(rig.Transport.WriteLog);
        Assert.False(report.HandBackConfirmed);
    }

    [Fact]
    public void Confirmation_prompt_names_the_levels_the_duration_and_the_abort_threshold()
    {
        var rig = new WriteTestRig(confirm: true, configure: o => o with { AssumeYes = false });

        _ = rig.Run();

        var prompt = rig.Confirmation.LastPrompt ?? "";
        Assert.Contains("level 2", prompt);
        Assert.Contains("level 5", prompt);
        Assert.Contains("0x80", prompt);
        Assert.Contains("75", prompt);
    }

    private static SimulatedEcOptions HotEcu(int temperatureC) => new()
    {
        DttOverrideInterval = null,
        IdleTemperatureC = temperatureC,
        AmbientTemperatureC = 25,   // keep the derived chassis sensors cool; only the CPU is hot
    };
}
