namespace ThinkFan.Core.Ec;

/// <summary>
/// Raw two-port IO, the only thing a platform backend has to provide.
/// </summary>
/// <remarks>
/// One instance maps to one EC port pair, because a backend may only be allowed to touch a
/// subset of ports (PawnIO's signed modules allowlist 0x62/0x66 for one module and
/// 0x1600-0x161F for another; see docs/EC-NOTES.md).
/// </remarks>
public interface IPortIo : IDisposable
{
    /// <summary>Human readable backend name.</summary>
    string Name { get; }

    /// <summary>Can this backend reach the given port pair?</summary>
    bool CanAccess(EcPortLayout layout);

    /// <summary>Reads one IO port.</summary>
    byte ReadPort(ushort port);

    /// <summary>Writes one IO port.</summary>
    void WritePort(ushort port, byte value);
}
