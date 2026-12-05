using ThinkFan.Core.Ec;

namespace ThinkFan.Core.Hardware;

/// <summary>
/// Platform-neutral hardware seam consumed by <c>ThinkFan.Service</c>: provides coherent
/// thermal/fan snapshots, allowlisted fan-level writes, verified BIOS hand-back, and optional
/// kernel watchdog management.
/// </summary>
public interface IFanHardware : IDisposable
{
    /// <summary>Human-readable backend name for diagnostics.</summary>
    string Name { get; }

    /// <summary>Reads one coherent snapshot of fan control, RPM, and temperature sensors.</summary>
    EcSnapshot ReadSnapshot();

    /// <summary>Reads only the current fan control state.</summary>
    FanLevel ReadControl();

    /// <summary>Applies an allowlisted fan level (0–7, 0x40, or 0x80) and verifies read-back.</summary>
    void SetControl(FanLevel level);

    /// <summary>Hands control back to the firmware/BIOS (0x80 / auto) and returns true when verified.</summary>
    bool HandToBios();

    /// <summary>Runs <paramref name="operation"/> under the backend's exclusive lock.</summary>
    T RunExclusive<T>(Func<T> operation);

    /// <summary>Arms or refreshes the hardware/kernel watchdog while ThinkFan owns the fan.</summary>
    void RefreshWatchdog(TimeSpan timeout) { }

    /// <summary>Disarms the hardware/kernel watchdog after BIOS hand-back is verified.</summary>
    void DisarmWatchdog() { }
}
