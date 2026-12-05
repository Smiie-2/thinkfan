namespace ThinkFan.Core.Ec;

/// <summary>
/// Minimal byte-level EC access surface. Everything above this interface (fan model,
/// curve engine, safety controller) is hardware independent and testable against
/// <see cref="FakeEcTransport"/>.
/// </summary>
/// <remarks>
/// Implementations must:
/// <list type="bullet">
/// <item>serialise access with the EC mutex (see <see cref="EcMutexNames"/>) or document why not,</item>
/// <item>throw on any IO failure — never return a fabricated byte,</item>
/// <item>throw when a wait times out instead of silently retrying forever.</item>
/// </list>
/// TPFC 2.3.3 returns <c>false</c> from <c>ReadByteFromEC</c> and lets the caller retry
/// (fancontrol/fanstuff.cpp:647-650); this project surfaces the failure as an exception so a
/// bug cannot be mistaken for a plausible reading, and so the safety controller can react.
/// </remarks>
public interface IEcTransport : IDisposable
{
    /// <summary>Human readable backend name for logs ("PawnIO:LpcACPIEC", "Simulator", ...).</summary>
    string Name { get; }

    /// <summary>True once the transport knowns which port layout works.</summary>
    bool IsOpen { get; }

    /// <summary>
    /// Reads one EC register.
    /// </summary>
    /// <param name="register">EC register offset, 0x00..0xFF.</param>
    /// <returns>The register value.</returns>
    /// <exception cref="EcTransportException">The read failed or timed out.</exception>
    byte ReadByte(byte register);

    /// <summary>
    /// Writes one EC register.
    /// </summary>
    /// <param name="register">EC register offset, 0x00..0xFF.</param>
    /// <param name="value">Value to write.</param>
    /// <exception cref="EcTransportException">The write failed or timed out.</exception>
    void WriteByte(byte register, byte value);

    /// <summary>
    /// Probes the transport and selects a working port layout.
    /// </summary>
    /// <exception cref="EcTransportException">No layout answered.</exception>
    void Open();
}

/// <summary>
/// Optional extension for <see cref="IEcTransport"/> implementations that support cooperative
/// multi-register locking across a full telemetry/control cycle.
/// </summary>
public interface IExclusiveEcTransport : IEcTransport
{
    /// <summary>Executes <paramref name="operation"/> under the transport's cooperative lock.</summary>
    T RunExclusive<T>(Func<T> operation);
}
