using ThinkFan.Core.Ec;

namespace ThinkFan.Probe;

/// <summary>
/// Strict wire-level write guard used only by <see cref="EcWriteVerifier"/>:
/// permits only 0x2F values 2, 5, and 0x80 (BIOS auto), and optionally 0x31 values 0x00/0x01.
/// </summary>
public sealed class ProbeWriteEcTransport(IEcTransport inner, bool allowFanSelect = true) : IEcTransport
{
    private readonly IEcTransport _inner = inner ?? throw new ArgumentNullException(nameof(inner));

    public string Name => _inner.Name;
    public bool IsOpen => _inner.IsOpen;
    public void Open() => _inner.Open();
    public byte ReadByte(byte register) => _inner.ReadByte(register);

    public void WriteByte(byte register, byte value)
    {
        if (register == EcRegisters.FanControl)
        {
            if (value is not (2 or 5 or EcRegisters.FanControlBiosBit))
                throw new InvalidOperationException(
                    $"Probe write guard rejected 0x2F value 0x{value:X2}; only 0x02, 0x05, and 0x80 are permitted.");
            _inner.WriteByte(register, value);
            return;
        }

        if (register == EcRegisters.FanSelect && allowFanSelect)
        {
            if (value is not (EcRegisters.FanSelectFan1 or EcRegisters.FanSelectFan2))
                throw new InvalidOperationException(
                    $"Probe write guard rejected 0x31 value 0x{value:X2}; only 0x00 and 0x01 are permitted.");
            _inner.WriteByte(register, value);
            return;
        }

        throw new InvalidOperationException(
            $"Probe write guard rejected write to register 0x{register:X2} (value 0x{value:X2}).");
    }

    public void Dispose() => _inner.Dispose();
}
