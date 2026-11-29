using ThinkFan.Core.Ec;

namespace ThinkFan.Probe;

/// <summary>Pass-through EC transport that makes any accidental write impossible.</summary>
public sealed class ReadOnlyEcTransport : IEcTransport
{
    private readonly IEcTransport _inner;

    public ReadOnlyEcTransport(IEcTransport inner) =>
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));

    public string Name => _inner.Name;
    public bool IsOpen => _inner.IsOpen;
    public byte ReadByte(byte register) => _inner.ReadByte(register);
    public void Open() => _inner.Open();

    public void WriteByte(byte register, byte value) =>
        throw new InvalidOperationException($"Read-only EC probe rejected write to register 0x{register:X2}.");

    public void Dispose() => _inner.Dispose();
}
