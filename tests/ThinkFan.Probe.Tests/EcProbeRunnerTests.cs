using Xunit;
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
    public async Task Sampling_reports_fan_temperatures_control_and_timing_without_writes()
    {
        var fake = new FakeEcTransport();
        var runner = new EcProbeRunner(
            new[] { new EcTransportCandidate("fake", () => fake) },
            sampleCount: 2,
            sampleInterval: TimeSpan.Zero);

        var report = await runner.RunAsync();

        Assert.Equal("FakeEc", report.TransportWorked);
        Assert.Equal(2, report.Samples.Count);
        Assert.All(report.Samples, sample =>
        {
            Assert.True(sample.Index > 0);
            Assert.True(sample.ElapsedMilliseconds >= 0);
            Assert.NotNull(sample.FanRpmLow);
            Assert.NotNull(sample.FanRpmHigh);
            Assert.NotNull(sample.FanRpm);
            Assert.Equal(8, sample.Temperatures.Count);
            Assert.Contains("0x78", sample.Temperatures.Keys);
            Assert.Contains("0x7F", sample.Temperatures.Keys);
            Assert.NotNull(sample.FanControl);
            Assert.Empty(sample.Errors);
        });
        Assert.Empty(fake.WriteLog);
    }

    [Fact]
    public async Task Falls_back_to_next_transport_when_first_candidate_cannot_read()
    {
        var failing = new FakeEcTransport { FailAllReads = true };
        var succeeding = new FakeEcTransport();
        var runner = new EcProbeRunner(
            new[]
            {
                new EcTransportCandidate("first", () => failing),
                new EcTransportCandidate("second", () => succeeding),
            },
            sampleCount: 1,
            sampleInterval: TimeSpan.Zero);

        var report = await runner.RunAsync();

        Assert.Equal("FakeEc", report.TransportWorked);
        Assert.Single(report.TransportErrors);
        Assert.Contains("first", report.TransportErrors[0]);
        Assert.Single(report.Samples);
        Assert.Empty(failing.WriteLog);
        Assert.Empty(succeeding.WriteLog);
    }
}
