namespace ThinkFan.Core.Ec;

/// <summary>Timing and behaviour knobs for the ACPI EC byte protocol.</summary>
public sealed class EcTransportOptions
{
    /// <summary>
    /// Budget for one "wait until the EC flag settles" loop.
    /// TPFC 2.3.3 uses <c>timeout = 1000</c> ms, polling every 10 ms (fancontrol/portio.cpp:46,52).
    /// </summary>
    public TimeSpan FlagTimeout { get; init; } = TimeSpan.FromMilliseconds(1000);

    /// <summary>Poll interval inside a wait loop. portio.cpp:49 (<c>sleepTicks = 10</c>).</summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromMilliseconds(10);

    /// <summary>
    /// How long to wait for the inter-process EC mutex before giving up with
    /// <see cref="EcBusyException"/>. TPFC retries a 100 ms lock 10 times (fancontrol/fanstuff.cpp:582-588).
    /// </summary>
    public TimeSpan MutexTimeout { get; init; } = TimeSpan.FromMilliseconds(1000);

    /// <summary>
    /// After the address byte is accepted, additionally wait for the output-buffer-full flag
    /// before reading the data port (strict ACPI behaviour).
    /// Default <c>false</c> = TPFC 2.3.3 behaviour, which reads the data port straight away
    /// (portio.cpp:105-113). mews-se's 2.7.0 rewrite kept the strict path behind a default-off
    /// switch (<c>STRICT_EC_READ_OBF_HANDLING = false</c>, fancontrol/portio.cpp:96) after
    /// testing on real ThinkPads, so the same default is used here.
    /// </summary>
    public bool RequireOutputBufferFull { get; init; }

    /// <summary>Drain a stale output buffer before starting a transaction (mews-se 2.7.0 portio.cpp:239-256).</summary>
    public bool DrainStaleOutput { get; init; } = true;

    /// <summary>
    /// Port layouts to try, in order. Defaults to <see cref="EcPortLayout.All"/>: 0x1604/0x1600
    /// first (what TPFC 2.3.3 selects, portio.cpp:71-75), then 0x66/0x62 (portio.cpp:80-89).
    /// </summary>
    public IReadOnlyList<EcPortLayout> Layouts { get; init; } = EcPortLayout.All;

    /// <summary>Delay hook, replaced in tests so simulations run instantly.</summary>
    public Action<TimeSpan> Sleep { get; init; } = DefaultSleep;

    /// <summary>Time source, replaced in tests.</summary>
    public Func<TimeSpan> Clock { get; init; } = DefaultClock;

    /// <summary>True when the shared EC mutex should be taken. Off only for tests.</summary>
    public bool UseEcMutex { get; init; } = true;

    private static void DefaultSleep(TimeSpan delay)
    {
        if (delay > TimeSpan.Zero) Thread.Sleep(delay);
    }

    private static TimeSpan DefaultClock() => TimeSpan.FromMilliseconds(Environment.TickCount64);
}
