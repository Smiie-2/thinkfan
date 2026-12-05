namespace ThinkFan.Core.Hardware;

/// <summary>
/// Configuration and overridable procfs/sysfs paths for <see cref="ThinkPadAcpiFan"/>.
/// Defaults target the standard Linux <c>thinkpad_acpi</c> kernel module; unit tests override the
/// paths to point at isolated temporary directories.
/// </summary>
public sealed class ThinkPadAcpiOptions
{
    /// <summary>Path to the thinkpad_acpi fan control procfs node.</summary>
    public string FanProcPath { get; init; } = "/proc/acpi/ibm/fan";

    /// <summary>Fallback procfs thermal sensor node when hwmon sensors are unavailable.</summary>
    public string ThermalProcPath { get; init; } = "/proc/acpi/ibm/thermal";

    /// <summary>Sysfs hwmon directory scanned for a device whose <c>name</c> is <c>thinkpad</c>.</summary>
    public string HwmonBasePath { get; init; } = "/sys/class/hwmon";

    /// <summary>Kernel module parameter indicating whether <c>fan_control=1</c> is active.</summary>
    public string ModuleFanControlParamPath { get; init; } = "/sys/module/thinkpad_acpi/parameters/fan_control";

    /// <summary>Must be true to allow writing fan levels or watchdog commands.</summary>
    public bool EnableWrites { get; init; }

    /// <summary>Permit <c>level disengaged</c> (0x40).</summary>
    public bool AllowFullSpeedLevel { get; init; } = true;

    /// <summary>
    /// Kernel watchdog duration in seconds armed when ThinkFan takes non-BIOS control.
    /// If the daemon hangs or is killed with SIGKILL, <c>thinkpad_acpi</c> automatically reverts
    /// the fan to <c>level auto</c> after this timeout.
    /// </summary>
    public int KernelWatchdogSeconds { get; init; } = 15;

    /// <summary>
    /// Optional command writer override for unit tests; when null, commands are written directly
    /// to <see cref="FanProcPath"/> without truncating procfs.
    /// </summary>
    public Action<string, string>? WriteProcCommand { get; init; }
}
