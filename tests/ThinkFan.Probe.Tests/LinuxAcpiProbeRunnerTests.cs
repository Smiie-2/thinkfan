using ThinkFan.Core.Hardware;
using ThinkFan.Probe;
using Xunit;

namespace ThinkFan.Probe.Tests;

public sealed class LinuxAcpiProbeRunnerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"thinkfan-lprobe-{Guid.NewGuid():N}");
    private readonly string _fanProc;
    private readonly string _hwmonBase;
    private readonly string _paramPath;

    public LinuxAcpiProbeRunnerTests()
    {
        Directory.CreateDirectory(_root);
        _fanProc = Path.Combine(_root, "fan");
        _hwmonBase = Path.Combine(_root, "hwmon");
        _paramPath = Path.Combine(_root, "fan_control");
        var hwmonDir = Path.Combine(_hwmonBase, "hwmon1");
        Directory.CreateDirectory(hwmonDir);

        File.WriteAllText(Path.Combine(hwmonDir, "name"), "thinkpad\n");
        File.WriteAllText(Path.Combine(hwmonDir, "temp1_input"), "46000\n");
        File.WriteAllText(_paramPath, "Y\n");
        WriteProc("auto", 2400);
    }

    private void WriteProc(string level, int speed) =>
        File.WriteAllText(_fanProc, $"status:\t\tenabled\nspeed:\t\t{speed}\nlevel:\t\t{level}\n");

    [Fact]
    public async Task Linux_probe_collects_samples_and_verifies_guarded_writes()
    {
        var runner = new LinuxAcpiProbeRunner(
            new ThinkPadAcpiOptions
            {
                FanProcPath = _fanProc,
                HwmonBasePath = _hwmonBase,
                ModuleFanControlParamPath = _paramPath,
                WriteProcCommand = (_, cmd) =>
                {
                    if (cmd.StartsWith("level ", StringComparison.Ordinal))
                    {
                        var arg = cmd["level ".Length..];
                        var rpm = arg switch
                        {
                            "2" => 2800,
                            "5" => 3700,
                            _ => 2400,
                        };
                        WriteProc(arg, rpm);
                    }
                },
            },
            sampleCount: 3,
            sampleInterval: TimeSpan.Zero,
            delay: _ => Task.CompletedTask);

        var report = await runner.RunReadOnlyAsync();
        Assert.Equal("Linux:thinkpad_acpi", report.TransportWorked);
        Assert.Equal(3, report.Samples.Count);
        Assert.True(report.Control.AlwaysBiosAuto);

        var writeReport = await runner.RunWriteVerificationAsync(
            holdDuration: TimeSpan.FromMilliseconds(10),
            pollInterval: TimeSpan.FromMilliseconds(5),
            biosSettleDuration: TimeSpan.Zero);

        Assert.Null(writeReport.AbortedReason);
        Assert.True(writeReport.BiosHandbackVerified);
        Assert.True(writeReport.RpmResponded);
        Assert.Equal(3, writeReport.Steps.Count);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch
        {
            // best-effort temp cleanup
        }
    }
}
