using ThinkFan.Core.Ec;
using ThinkFan.Core.Hardware;
using Xunit;

namespace ThinkFan.Core.Tests;

public sealed class ThinkPadAcpiFanTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"thinkfan-acpi-{Guid.NewGuid():N}");
    private readonly string _fanProc;
    private readonly string _thermalProc;
    private readonly string _hwmonBase;
    private readonly string _thinkpadHwmon;
    private readonly string _paramPath;
    private readonly List<string> _commands = [];

    public ThinkPadAcpiFanTests()
    {
        Directory.CreateDirectory(_root);
        _fanProc = Path.Combine(_root, "fan");
        _thermalProc = Path.Combine(_root, "thermal");
        _hwmonBase = Path.Combine(_root, "hwmon");
        _thinkpadHwmon = Path.Combine(_hwmonBase, "hwmon3");
        _paramPath = Path.Combine(_root, "fan_control");
        Directory.CreateDirectory(_thinkpadHwmon);

        File.WriteAllText(Path.Combine(_thinkpadHwmon, "name"), "thinkpad\n");
        File.WriteAllText(Path.Combine(_thinkpadHwmon, "temp1_input"), "48000\n");
        File.WriteAllText(Path.Combine(_thinkpadHwmon, "temp2_input"), "52000\n");
        File.WriteAllText(Path.Combine(_thinkpadHwmon, "temp3_input"), "-128000\n");

        WriteFanProc("auto", 2650);
    }

    private void WriteFanProc(string level, int speed) =>
        File.WriteAllText(_fanProc,
            $"status:\t\tenabled\nspeed:\t\t{speed}\nlevel:\t\t{level}\ncommands:\tlevel <level> (<level> is 0-7, auto, disengaged, full-speed)\ncommands:\twatchdog <timeout> (<timeout> is 0 (off), 1-120 (seconds))\n");

    private ThinkPadAcpiFan CreateFan(bool enableWrites = false) => new(new ThinkPadAcpiOptions
    {
        FanProcPath = _fanProc,
        ThermalProcPath = _thermalProc,
        HwmonBasePath = _hwmonBase,
        ModuleFanControlParamPath = _paramPath,
        EnableWrites = enableWrites,
        AllowFullSpeedLevel = true,
        KernelWatchdogSeconds = 15,
        WriteProcCommand = (_, cmd) =>
        {
            _commands.Add(cmd);
            if (cmd.StartsWith("level ", StringComparison.Ordinal))
            {
                var arg = cmd["level ".Length..];
                var rpm = arg == "0" ? 0 : arg == "disengaged" ? 5100 : 2800;
                WriteFanProc(arg, rpm);
            }
        },
    });

    [Fact]
    public void Reads_snapshot_from_fan_proc_and_thinkpad_hwmon()
    {
        using var fan = CreateFan();
        var snap = fan.ReadSnapshot();

        Assert.Equal(FanLevel.BiosAuto, snap.Control);
        Assert.True(snap.BiosOwnsFan);
        Assert.Equal(2650, snap.FanRpm);
        Assert.Equal(48, snap.CpuTemperature);
        Assert.Equal(52, snap.MaxTemperature);
        Assert.Null(snap.Temperatures[2].Celsius);
    }

    [Theory]
    [InlineData("auto", 0x80)]
    [InlineData("0", 0)]
    [InlineData("5", 5)]
    [InlineData("7", 7)]
    [InlineData("disengaged", 0x40)]
    [InlineData("full-speed", 0x40)]
    public void Parses_all_thinkpad_acpi_fan_levels(string rawLevel, byte expectedByte)
    {
        WriteFanProc(rawLevel, 3100);
        using var fan = CreateFan();

        Assert.Equal(FanLevel.FromRaw(expectedByte), fan.ReadControl());
    }

    [Fact]
    public void Marks_implausible_rpm_as_negative_one()
    {
        WriteFanProc("3", EcRegisters.MaxPlausibleRpm + 500);
        using var fan = CreateFan();

        Assert.Equal(-1, fan.ReadSnapshot().FanRpm);
    }

    [Fact]
    public void Falls_back_to_thermal_proc_when_hwmon_is_missing()
    {
        Directory.Delete(_thinkpadHwmon, recursive: true);
        File.WriteAllText(_thermalProc, "temperatures:\t44 49 -128 0 128 38\n");

        using var fan = CreateFan();
        var snap = fan.ReadSnapshot();

        Assert.Equal(44, snap.CpuTemperature);
        Assert.Equal(49, snap.MaxTemperature);
        Assert.Null(snap.Temperatures[2].Celsius);
        Assert.Null(snap.Temperatures[3].Celsius);
        Assert.Null(snap.Temperatures[4].Celsius);
        Assert.Equal(38, snap.Temperatures[5].Celsius);
    }

    [Fact]
    public void Refuses_writes_when_readonly_or_outside_allowlist()
    {
        using var readOnlyFan = CreateFan(enableWrites: false);
        Assert.Throws<InvalidOperationException>(() => readOnlyFan.SetControl(FanLevel.Level2));
        Assert.Empty(_commands);

        using var liveFan = CreateFan(enableWrites: true);
        Assert.Throws<InvalidOperationException>(() => liveFan.SetControl(FanLevel.FromRaw(0x20)));
        Assert.Empty(_commands);
    }

    [Fact]
    public void Writes_allowlisted_levels_arms_watchdog_and_disarms_on_bios_handback()
    {
        using var fan = CreateFan(enableWrites: true);

        fan.SetControl(FanLevel.Level5);
        Assert.Equal(["level 5", "watchdog 15"], _commands);
        Assert.Equal(FanLevel.Level5, fan.ReadControl());

        fan.SetControl(FanLevel.FullSpeed);
        Assert.Equal(["level 5", "watchdog 15", "level disengaged", "watchdog 15"], _commands);

        fan.RefreshWatchdog(TimeSpan.FromSeconds(15));
        Assert.Equal("watchdog 15", _commands[^1]);

        Assert.True(fan.HandToBios());
        Assert.Equal("level auto", _commands[^2]);
        Assert.Equal("watchdog 0", _commands[^1]);
        Assert.True(fan.ReadControl().IsBiosAuto);
    }

    [Fact]
    public void Throws_when_proc_files_are_missing_or_corrupt()
    {
        File.Delete(_fanProc);
        using var fan = CreateFan();
        Assert.Throws<EcTransportException>(() => fan.ReadSnapshot());

        File.WriteAllText(_fanProc, "status:\t\tenabled\n");
        Assert.Throws<EcTransportException>(() => fan.ReadControl());
    }

    [Fact]
    public void Detects_fan_control_module_parameter()
    {
        File.WriteAllText(_paramPath, "Y\n");
        Assert.True(ThinkPadAcpiFan.IsFanControlEnabled(_paramPath, _fanProc));

        File.WriteAllText(_paramPath, "N\n");
        Assert.False(ThinkPadAcpiFan.IsFanControlEnabled(_paramPath, _fanProc));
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
