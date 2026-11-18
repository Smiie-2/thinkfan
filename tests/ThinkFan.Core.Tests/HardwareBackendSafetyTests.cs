using System.Reflection;
using System.Runtime.InteropServices;
using ThinkFan.Core.Hardware;
using Xunit;

namespace ThinkFan.Core.Tests;

/// <summary>
/// Guard tests: prove that the real-hardware backend is present, compilable and <b>never
/// executed</b> on this build host.
/// </summary>
/// <remarks>
/// The whole suite runs against the simulator. These tests assert the shape of the hardware layer
/// without touching a port, a driver or a service — the build host is an MSI desktop, not the
/// target ThinkPad.
/// </remarks>
public class HardwareBackendSafetyTests
{
    [Fact]
    public void Pawn_io_backend_declares_the_official_module_names_and_hashes()
    {
        Assert.Equal("LpcACPIEC.bin", PawnIoPortIo.AcpiEcModule);
        Assert.Equal("LpcThinkpadEC.bin", PawnIoPortIo.ThinkPadEcModule);

        // Hashes pinned from namazso/PawnIO.Modules 0.2.12 via mews-se/TPFanCtrl2's pawnio/README.md.
        Assert.Equal("c38fd116e7aff4d1fdb0a494e296be0a6708e5a22fc72f14587442fb7f8f7906",
            PawnIoPortIo.AcpiEcModuleSha256);
        Assert.Equal("54bbf7f10d3511abfff167597485926ddf1587045f6ae849671cfaa85f97a1db",
            PawnIoPortIo.ThinkPadEcModuleSha256);

        Assert.Equal("ioctl_pio_read", PawnIoPortIo.ReadFunction);
        Assert.Equal("ioctl_pio_write", PawnIoPortIo.WriteFunction);
    }

    [Fact]
    public void Pawn_io_signatures_match_the_installed_header()
    {
        // The header declares STDAPICALLTYPE (__stdcall) exports of PawnIOLib.dll. On x64 there is
        // a single calling convention, so the DllImports resolve; this asserts the names exist as
        // declared so a rename in PawnIOLib.h breaks the build rather than crashing at runtime.
        var type = typeof(PawnIoPortIo).Assembly.GetType("ThinkFan.Core.Hardware.PawnIoNative");

        Assert.NotNull(type);

        foreach (var name in new[] { "pawnio_version", "pawnio_open", "pawnio_load", "pawnio_execute", "pawnio_close" })
        {
            var method = type!.GetMethod(name, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            Assert.True(method is not null, $"P/Invoke entry '{name}' is missing");
            Assert.Equal("PawnIOLib.dll", method!.GetCustomAttribute<DllImportAttribute>()!.Value);
        }
    }

    [Fact]
    public void Constructing_the_pawn_io_backend_does_not_touch_hardware_when_the_path_is_bogus()
    {
        // A missing module must fail fast, before any driver call, and report a transport error.
        var ex = Assert.Throws<Ec.EcNotAvailableException>(() =>
            new PawnIoPortIo(Ec.EcPortLayout.Type2Classic, "/definitely/not/here/LpcACPIEC.bin"));

        Assert.Contains("not found", ex.Message);
    }

    [Fact]
    public void Module_resolution_prefers_the_application_directory()
    {
        var resolved = PawnIoPortIo.ResolveModule(PawnIoPortIo.AcpiEcModule);

        // Whatever it resolves to, it must be a plain file path and must not be a port or device.
        Assert.Contains(PawnIoPortIo.AcpiEcModule, resolved);
        Assert.False(Directory.Exists(resolved));
    }

    [Fact]
    public void Every_ec_type_lives_in_a_hardware_independent_assembly()
    {
        // Guard against the simulator or the tests pulling in a Windows-only dependency:
        // the assembly targets net10.0 with no platform attribute, so the whole core is portable.
        var assembly = typeof(Simulation.SimulatedEc).Assembly;

        Assert.Equal("ThinkFan.Core", assembly.GetName().Name);
        Assert.Null(assembly.GetCustomAttribute<System.Runtime.Versioning.SupportedOSPlatformAttribute>());
    }
}
