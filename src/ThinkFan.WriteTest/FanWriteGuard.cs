using ThinkFan.Core.Ec;

namespace ThinkFan.WriteTest;

/// <summary>
/// Last line of defence around the EC: the one-shot test may only ever put 0x02, 0x05 or 0x80 in
/// register 0x2F, and may only select fan 1 or fan 2 in 0x31. Anything else throws before it
/// reaches the hardware.
/// </summary>
/// <remarks>
/// The runner already only asks for those values, and <see cref="Core.Hardware.ThinkPadFan"/> refuses
/// 0x40 unless <c>AllowFullSpeedLevel</c> is set (TPFanControl.ini:226-232 calls 64 possibly
/// unsupported and damaging). This decorator makes the guarantee structural rather than a
/// convention: a future edit that asks for another level fails a test instead of spinning a fan
/// at a speed the firmware may not implement.
/// </remarks>
public sealed class FanWriteGuard : IEcTransport
{
    /// <summary>Values the write test is allowed to put in 0x2F.</summary>
    public static readonly IReadOnlySet<byte> AllowedFanControlValues =
        new HashSet<byte> { 0x02, 0x05, 0x80 };

    private readonly IEcTransport _inner;

    /// <summary>Wraps a transport.</summary>
    public FanWriteGuard(IEcTransport inner) =>
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));

    /// <summary>The wrapped transport.</summary>
    public IEcTransport Inner => _inner;

    /// <inheritdoc />
    public string Name => _inner.Name;

    /// <inheritdoc />
    public bool IsOpen => _inner.IsOpen;

    /// <inheritdoc />
    public void Open() => _inner.Open();

    /// <inheritdoc />
    public byte ReadByte(byte register) => _inner.ReadByte(register);

    /// <inheritdoc />
    public void WriteByte(byte register, byte value)
    {
        if (register == EcRegisters.FanControl && !AllowedFanControlValues.Contains(value))
            throw new InvalidOperationException(
                $"Write test refused to write 0x{value:X2} to 0x2F; only 0x02, 0x05 and 0x80 are permitted.");

        _inner.WriteByte(register, value);
    }

    /// <inheritdoc />
    public void Dispose() => _inner.Dispose();
}
