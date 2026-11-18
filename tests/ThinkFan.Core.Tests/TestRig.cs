using ThinkFan.Core.Ec;
using ThinkFan.Core.Hardware;
using ThinkFan.Core.Simulation;

namespace ThinkFan.Core.Tests;

/// <summary>Shared helpers that build simulated rigs. No test ever touches real hardware.</summary>
public static class TestRig
{
    /// <summary>
    /// Transport options for tests: an injected sleeper, a frozen clock and no system mutex, so the
    /// suite runs in milliseconds and never creates a <c>Global\</c> kernel object.
    /// </summary>
    public static EcTransportOptions FastOptions(Action<TimeSpan>? sleep = null) => new()
    {
        Sleep = sleep ?? (_ => { }),
        Clock = () => TimeSpan.Zero,
        UseEcMutex = false,
        FlagTimeout = TimeSpan.FromMilliseconds(50),
        PollInterval = TimeSpan.Zero,
    };

    /// <summary>
    /// Options for a timeout test: the clock advances by <paramref name="pollStep"/> on every poll,
    /// so a stalled EC reaches the timeout without any real waiting.
    /// </summary>
    public static EcTransportOptions TimeoutOptions(TimeSpan flagTimeout, TimeSpan pollStep, Action<TimeSpan>? sleep = null)
    {
        var now = TimeSpan.Zero;

        return new EcTransportOptions
        {
            Sleep = delay =>
            {
                now += delay == TimeSpan.Zero ? pollStep : delay;
                sleep?.Invoke(delay);
            },
            Clock = () => now,
            UseEcMutex = false,
            FlagTimeout = flagTimeout,
            PollInterval = pollStep,
        };
    }

    /// <summary>Builds a fan over the byte-level fake transport.</summary>
    public static (ThinkPadFan Fan, FakeEcTransport Transport, SimulatedEc Ecu) CreateFakeFan(
        SimulatedEcOptions? ecuOptions = null)
    {
        var ecu = new SimulatedEc(ecuOptions);
        var transport = new FakeEcTransport(ecu, FastOptions());
        transport.Open();

        var fan = new ThinkPadFan(transport, FastFanOptions());
        return (fan, transport, ecu);
    }

    /// <summary>Fan options with every delay removed.</summary>
    public static ThinkPadFanOptions FastFanOptions(int writeAttempts = 3) => new()
    {
        Sleep = _ => { },
        WriteAttempts = writeAttempts,
        WriteRetryDelay = TimeSpan.Zero,
        SelectSettleDelay = TimeSpan.Zero,
    };

    /// <summary>Builds the real protocol stack over the port-level simulation.</summary>
    public static (AcpiEcTransport Transport, SimulatedPortIo PortIo, SimulatedEc Ecu) CreateProtocolTransport(
        EcPortLayout? layout = null,
        EcTransportOptions? options = null)
    {
        var ecu = new SimulatedEc();
        var portIo = ecu.CreatePortIo(layout);
        var transport = new AcpiEcTransport(
            portIo,
            options ?? FastOptions(),
            new EcMutexGate(Array.Empty<string>()));

        return (transport, portIo, ecu);
    }
}
