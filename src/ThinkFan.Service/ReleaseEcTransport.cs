using ThinkFan.Core.Ec;
using ThinkFan.Core.Hardware;

namespace ThinkFan.Service;

/// <summary>Release wire-level limit: only 0x2F, only exact demonstrated values, never fan select.</summary>
public sealed class ReleaseEcTransport(IEcTransport inner, bool writes) : IEcTransport
{
    public static ThinkPadFan CreateFan(IEcTransport inner, bool writes) => new(new ReleaseEcTransport(inner, writes),
        new ThinkPadFanOptions { UseDedicatedFanRegisters = true, ReadExtendedSensors = false, WriteAttempts = 1 });

    public string Name => inner.Name;
    public bool IsOpen => inner.IsOpen;
    public void Open() => inner.Open();
    public byte ReadByte(byte register) => inner.ReadByte(register);
    public void WriteByte(byte register, byte value)
    {
        if (!writes || register != EcRegisters.FanControl || value is not (2 or 5 or 0x80))
            throw new InvalidOperationException("EC write is outside the release allowlist.");
        inner.WriteByte(register, value);
    }
    public T RunExclusive<T>(Func<T> operation) => inner is AcpiEcTransport ec ? ec.RunExclusive(operation) : operation();
    public void Dispose() => inner.Dispose();
}
