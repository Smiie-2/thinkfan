using ThinkFan.Core.Ec;

namespace ThinkFan.Core.Hardware;

/// <summary>
/// <see cref="IPortIo"/> over PawnIO's signed LPC modules: raw IN/OUT byte access to exactly the
/// ports the loaded module allows.
/// </summary>
/// <remarks>
/// <para>
/// Two official modules exist (see docs/EC-NOTES.md):
/// <c>LpcACPIEC.bin</c> exposes the classic ACPI EC ports 0x62/0x66, and
/// <c>LpcThinkpadEC.bin</c> exposes the ThinkPad EC window 0x1600-0x161F. Both are loaded and
/// driven through <see cref="PawnIoNative"/>: <c>pawnio_open</c> once, <c>pawnio_load</c> with the
/// blob's bytes, then <c>pawnio_execute("ioctl_pio_read", port)</c> /
/// <c>pawnio_execute("ioctl_pio_write", port, value)</c> per access.
/// </para>
/// <para>
/// <b>This type is never constructed by the test suite and must never run on the build host.</b>
/// It is only reachable from code that has already decided real hardware is present; constructing
/// it on a machine without the driver or module throws before any port is touched.
/// </para>
/// </remarks>
public sealed class PawnIoPortIo : IPortIo
{
    /// <summary>Function name inside the module that reads a port. mews-se 2.7.0 portaccess.cpp:419.</summary>
    public const string ReadFunction = "ioctl_pio_read";

    /// <summary>Function name inside the module that writes a port. mews-se 2.7.0 portaccess.cpp:440.</summary>
    public const string WriteFunction = "ioctl_pio_write";

    /// <summary>Module that serves the classic ACPI EC ports 0x62/0x66.</summary>
    public const string AcpiEcModule = "LpcACPIEC.bin";

    /// <summary>Module that serves the ThinkPad EC window 0x1600-0x161F.</summary>
    public const string ThinkPadEcModule = "LpcThinkpadEC.bin";

    /// <summary>
    /// sha256 of the official <c>LpcACPIEC.bin</c> from namazso/PawnIO.Modules release 0.2.12
    /// (pinned in mews-se/TPFanCtrl2 fancontrol/pawnio/README.md:22).
    /// </summary>
    public const string AcpiEcModuleSha256 = "c38fd116e7aff4d1fdb0a494e296be0a6708e5a22fc72f14587442fb7f8f7906";

    /// <summary>sha256 of the official <c>LpcThinkpadEC.bin</c> (same README:23).</summary>
    public const string ThinkPadEcModuleSha256 = "54bbf7f10d3511abfff167597485926ddf1587045f6ae849671cfaa85f97a1db";

    private static readonly EcPortLayout AcpiNativeLayout = new(0x66, 0x62, "ACPI_EC_TYPE2");
    private static readonly EcPortLayout ThinkPadWindowLayout = new(0x1604, 0x1600, "ACPI_EC_TYPE1");

    private readonly nint _handle;
    private readonly EcPortLayout _layout;
    private bool _disposed;

    /// <summary>Creates a backend for one EC port layout, loading the matching module.</summary>
    /// <param name="layout"><see cref="EcPortLayout.Type2Classic"/> or <see cref="EcPortLayout.Type1ThinkPad"/>.</param>
    /// <param name="modulePath">Path to the module blob; when null a search is performed.</param>
    /// <exception cref="EcNotAvailableException">The driver, the library or the module is missing.</exception>
    public PawnIoPortIo(EcPortLayout layout, string? modulePath = null, string? expectedModuleSha256 = null)
    {
        _layout = Normalise(layout);
        var module = modulePath ?? ResolveModule(ModuleNameFor(_layout));

        if (!File.Exists(module))
            throw new EcNotAvailableException($"PawnIO module not found: {module}.");

        var blob = File.ReadAllBytes(module);
        if (expectedModuleSha256 is not null && !Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(blob))
                .Equals(expectedModuleSha256, StringComparison.OrdinalIgnoreCase))
            throw new EcNotAvailableException("PawnIO module does not match its required SHA-256.");

        nint handle;
        try
        {
            handle = PawnIoNative.Open();
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            throw new EcNotAvailableException(
                "PawnIOLib.dll could not be loaded; install PawnIO or run on a machine that has it.", ex);
        }
        catch (InvalidOperationException ex)
        {
            throw new EcNotAvailableException($"pawnio_open failed: {ex.Message} (driver not running, not elevated, or blocked by Windows).", ex);
        }

        try
        {
            PawnIoNative.Load(handle, blob);
            VerifyModuleAnswers(handle);
        }
        catch (Exception ex)
        {
            PawnIoNative.Close(handle);
            throw new EcNotAvailableException(
                $"PawnIO refused module '{Path.GetFileName(module)}' " +
                "(wrong machine, unsigned or damaged module?).", ex);
        }

        _handle = handle;
    }

    /// <inheritdoc />
    public string Name => $"PawnIO:{ModuleNameFor(_layout)}";

    /// <summary>Layout this backend serves.</summary>
    public EcPortLayout Layout => _layout;

    /// <summary>PawnIOLib version, for logs.</summary>
    public static uint LibraryVersion => PawnIoNative.Version();

    /// <inheritdoc />
    public bool CanAccess(EcPortLayout layout)
    {
        var normalised = Normalise(layout);
        return normalised.ControlPort == _layout.ControlPort && normalised.DataPort == _layout.DataPort;
    }

    /// <inheritdoc />
    public byte ReadPort(ushort port)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        EnsureAllowed(port);

        return ReadPortFrom(_handle, port);
    }

    /// <inheritdoc />
    public void WritePort(ushort port, byte value)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        EnsureAllowed(port);

        PawnIoNative.Execute(_handle, WriteFunction, new ulong[] { port, value }, 0, out _);
    }

    /// <summary>
    /// Reads the status byte once so a module that loads but cannot reach its ports fails here
    /// instead of during the first real transaction (mews-se 2.7.0 portaccess.cpp:242-250).
    /// </summary>
    private void VerifyModuleAnswers(nint handle)
    {
        _ = ReadPortFrom(handle, _layout.ControlPort);
    }

    private static byte ReadPortFrom(nint handle, ushort port)
    {
        var count = PawnIoNative.Execute(handle, ReadFunction, new ulong[] { port }, 1, out var output);
        if (count != 1 || output[0] > byte.MaxValue)
            throw new EcTransportException("PawnIO returned an invalid byte response.", null, "port-read");
        return (byte)output[0];
    }

    private void EnsureAllowed(ushort port)
    {
        var ok = _layout.ControlPort == 0x1604
            ? port is >= 0x1600 and <= 0x161F
            : port == 0x62 || port == 0x66;

        if (!ok)
            throw new EcTransportException($"Port 0x{port:X4} is outside the range served by '{ModuleNameFor(_layout)}'.",
                null, "port-allowlist");
    }

    private static EcPortLayout Normalise(EcPortLayout layout) =>
        layout.ControlPort == 0x1604 || layout.DataPort == 0x1600
            ? ThinkPadWindowLayout
            : layout.ControlPort == 0x66 || layout.DataPort == 0x62
                ? AcpiNativeLayout
                : layout;

    private static string ModuleNameFor(EcPortLayout layout) =>
        layout.ControlPort == 0x1604 ? ThinkPadEcModule : AcpiEcModule;

    /// <summary>
    /// Looks for a module blob next to the application, in the app base directory, and in the
    /// PawnIO install directory.
    /// </summary>
    public static string ResolveModule(string moduleName)
    {
        var candidates = new List<string>
        {
            Path.Combine(AppContext.BaseDirectory, moduleName),
            Path.Combine(AppContext.BaseDirectory, "pawnio", moduleName),
        };

        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!string.IsNullOrEmpty(programFiles))
        {
            candidates.Add(Path.Combine(programFiles, "PawnIO", moduleName));
            candidates.Add(Path.Combine(programFiles, "PawnIO", "modules", moduleName));
        }

        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate)) return candidate;
        }

        return candidates[0];
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        PawnIoNative.Close(_handle);
        GC.SuppressFinalize(this);
    }
}
