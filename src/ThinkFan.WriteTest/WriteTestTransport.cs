using ThinkFan.Core.Ec;

namespace ThinkFan.WriteTest;

/// <summary>
/// One transport the write test may try, in order. Mirrors
/// <c>EcProbeRunner.CreateDefaultCandidates</c>: the ThinkPad window at 0x1604/0x1600 first,
/// then the classic ACPI EC ports 0x66/0x62 (TPFC 2.3.3 fancontrol/portio.cpp:71-91).
/// </summary>
/// <param name="Name">Layout name, for the report.</param>
/// <param name="Create">Builds the transport lazily, so listing candidates touches no hardware.</param>
public sealed record WriteTestTransportCandidate(string Name, Func<IEcTransport> Create)
{
    /// <summary>
    /// Candidates in TPFC's preference order. Each is a <see cref="AcpiEcTransport"/> over
    /// <see cref="Core.Hardware.PawnIoPortIo"/>, pinned to that one layout so the fallback is visible
    /// in the report. The factories are lazy: enumerating this list opens nothing.
    /// </summary>
    public static IReadOnlyList<WriteTestTransportCandidate> CreateDefault() => new[]
    {
        Candidate(EcPortLayout.Type1ThinkPad),
        Candidate(EcPortLayout.Type2Classic),
    };

    private static WriteTestTransportCandidate Candidate(EcPortLayout layout) => new(
        layout.Name,
        () => new AcpiEcTransport(
            new Core.Hardware.PawnIoPortIo(layout),
            new EcTransportOptions { Layouts = new[] { layout } }));
}
