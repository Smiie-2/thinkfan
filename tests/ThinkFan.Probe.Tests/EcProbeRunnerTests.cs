using Xunit;
using ThinkFan.Core.Ec;
using ThinkFan.Core.Simulation;
using ThinkFan.Probe;

namespace ThinkFan.Probe.Tests;

public sealed class EcProbeRunnerTests
{
    [Fact]
    public void Read_only_transport_rejects_writes()
    {
        var inner = new FakeEcTransport();
        var transport = new ReadOnlyEcTransport(inner);
        transport.Open();

        var exception = Assert.Throws<InvalidOperationException>(() => transport.WriteByte(0x2F, 0x80));

        Assert.Contains("Read-only", exception.Message);
        Assert.Empty(inner.WriteLog);
        transport.Dispose();
    }

    [Fact]
    public async Task Sampling_reports_all_12_sensors_fan_select_and_summaries_without_writes()
    {
        var ecu = new SimulatedEc(new SimulatedEcOptions
        {
            DttOverrideInterval = null,
            IdleTemperatureC = 45,
            InitialFanControl = 0x80,
        });
        ecu.Write(0xC0, 41);
        var fake = new FakeEcTransport(ecu);

        var runner = new EcProbeRunner(
            new[] { new EcTransportCandidate("fake", () => fake, "LpcACPIEC.bin") },
            sampleCount: 3,
            sampleInterval: TimeSpan.Zero);

        var report = await runner.RunAsync();

        Assert.Equal("FakeEc", report.TransportWorked);
        Assert.Equal(3, report.Samples.Count);
        Assert.All(report.Samples, sample =>
        {
            Assert.True(sample.Index > 0);
            Assert.True(sample.ElapsedMilliseconds >= 0);
            Assert.NotNull(sample.FanRpmLow);
            Assert.NotNull(sample.FanRpmHigh);
            Assert.NotNull(sample.FanRpm);
            Assert.Equal(12, sample.Temperatures.Count);
            Assert.Contains("0x78", sample.Temperatures.Keys);
            Assert.Contains("0xC0", sample.Temperatures.Keys);
            Assert.Contains("0xC3", sample.Temperatures.Keys);
            Assert.Equal((byte)0x80, sample.FanControl);
            Assert.Equal((byte)0x00, sample.FanSelect);
            Assert.Empty(sample.Errors);
        });
        Assert.True(report.Control.AlwaysBiosAuto);
        Assert.Contains("0x80", report.Control.ObservedControlsHex);
        Assert.Contains("0x00", report.Control.ObservedFanSelectHex);
        var cpuSummary = Assert.Single(report.SensorSummaries, s => s.RegisterHex == "0x78");
        Assert.Equal(3, cpuSummary.ValidSamples);
        Assert.Equal(45, cpuSummary.MinCelsius);
        Assert.Equal(45, cpuSummary.MaxCelsius);
        Assert.Empty(fake.WriteLog);
    }

    [Fact]
    public async Task Probes_both_layouts_even_when_first_succeeds_and_falls_back_when_first_fails()
    {
        var firstOk = new FakeEcTransport(new SimulatedEc(new SimulatedEcOptions { DttOverrideInterval = null }));
        var secondOk = new FakeEcTransport(new SimulatedEc(new SimulatedEcOptions { DttOverrideInterval = null }));

        var bothRunner = new EcProbeRunner(
            new[]
            {
                new EcTransportCandidate("ACPI_EC_TYPE1", () => firstOk, "LpcThinkpadEC.bin"),
                new EcTransportCandidate("ACPI_EC_TYPE2", () => secondOk, "LpcACPIEC.bin"),
            },
            sampleCount: 1,
            sampleInterval: TimeSpan.Zero);

        var bothReport = await bothRunner.RunAsync();
        Assert.Equal(2, bothReport.TransportProbes.Count);
        Assert.All(bothReport.TransportProbes, tp => Assert.True(tp.Succeeded));
        Assert.Empty(firstOk.WriteLog);
        Assert.Empty(secondOk.WriteLog);

        var failing = new FakeEcTransport { FailAllReads = true };
        var succeeding = new FakeEcTransport(new SimulatedEc(new SimulatedEcOptions { DttOverrideInterval = null }));
        var fallbackRunner = new EcProbeRunner(
            new[]
            {
                new EcTransportCandidate("first", () => failing),
                new EcTransportCandidate("second", () => succeeding),
            },
            sampleCount: 1,
            sampleInterval: TimeSpan.Zero);

        var fallbackReport = await fallbackRunner.RunAsync();
        Assert.Equal("FakeEc", fallbackReport.TransportWorked);
        Assert.Single(fallbackReport.TransportErrors);
        Assert.Contains("first", fallbackReport.TransportErrors[0]);
        Assert.Equal(2, fallbackReport.TransportProbes.Count);
        Assert.False(fallbackReport.TransportProbes[0].Succeeded);
        Assert.True(fallbackReport.TransportProbes[1].Succeeded);
    }
}
