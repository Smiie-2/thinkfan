using ThinkFan.Core.Ec;
using ThinkFan.Core.Hardware;

namespace ThinkFan.Service;

/// <summary>Release wire-level limit: only 0x2F, levels 0–7, Disengaged (0x40), or BIOS auto (0x80), never fan select.</summary>
public sealed class ReleaseEcTransport(IEcTransport inner, bool writes) : IExclusiveEcTransport
{
    public static ThinkPadFan CreateFan(IEcTransport inner, bool writes) => new(new ReleaseEcTransport(inner, writes),
        new ThinkPadFanOptions { UseDedicatedFanRegisters = true, ReadExtendedSensors = false, WriteAttempts = 1, AllowFullSpeedLevel = true });

    public string Name => inner.Name;
    public bool IsOpen => inner.IsOpen;
    public void Open() => inner.Open();
    public byte ReadByte(byte register) => inner.ReadByte(register);
    public void WriteByte(byte register, byte value)
    {
        if (!writes || register != EcRegisters.FanControl || value is not ((<= 7) or 0x40 or 0x80))
            throw new InvalidOperationException("EC write is outside the release allowlist.");
        inner.WriteByte(register, value);
    }
    public T RunExclusive<T>(Func<T> operation) => inner is IExclusiveEcTransport ec ? ec.RunExclusive(operation) : operation();
    public void Dispose() => inner.Dispose();
}
