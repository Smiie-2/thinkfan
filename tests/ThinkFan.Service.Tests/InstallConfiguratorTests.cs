using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using ThinkFan.Core.Hardware;
using ThinkFan.Service;
using Xunit;

namespace ThinkFan.Service.Tests;

[SupportedOSPlatform("windows")]
public sealed class InstallConfiguratorTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"thinkfan-cfg-{Guid.NewGuid():N}");

    public InstallConfiguratorTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public void Stages_pawnio_dll_verifies_module_hash_and_writes_config()
    {
        if (!OperatingSystem.IsWindows()) return;
        var installDir = Path.Combine(_tempRoot, "ThinkFan");
        var pawnIoDir = Path.Combine(_tempRoot, "PawnIO");
        Directory.CreateDirectory(installDir);
        Directory.CreateDirectory(pawnIoDir);

        var moduleBytes = "signed-module-stub"u8.ToArray();
        var modulePath = Path.Combine(installDir, PawnIoPortIo.AcpiEcModule);
        File.WriteAllBytes(modulePath, moduleBytes);
        var expectedHash = Convert.ToHexString(SHA256.HashData(moduleBytes)).ToLowerInvariant();

        var dllBytes = "pawnio-dll-stub"u8.ToArray();
        File.WriteAllBytes(Path.Combine(pawnIoDir, "PawnIOLib.dll"), dllBytes);

        InstallConfigurator.Configure(
            installDir,
            pawnIoDir,
            "live",
            applyProtectedAcl: false,
            expectedModuleSha256: expectedHash,
            resolveInteractiveSid: () => "S-1-5-21-100-200-300-1001");

        Assert.Equal("live", File.ReadAllText(Path.Combine(installDir, "control.mode")));
        Assert.Equal("S-1-5-21-100-200-300-1001", File.ReadAllText(Path.Combine(installDir, "client.sid")));
        Assert.Equal(dllBytes, File.ReadAllBytes(Path.Combine(installDir, "PawnIOLib.dll")));
    }

    [Fact]
    public void Rejects_mismatched_module_hash_and_invalid_mode()
    {
        if (!OperatingSystem.IsWindows()) return;
        var installDir = Path.Combine(_tempRoot, "ThinkFan");
        var pawnIoDir = Path.Combine(_tempRoot, "PawnIO");
        Directory.CreateDirectory(installDir);
        Directory.CreateDirectory(pawnIoDir);
        File.WriteAllBytes(Path.Combine(installDir, PawnIoPortIo.AcpiEcModule), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(pawnIoDir, "PawnIOLib.dll"), [4, 5, 6]);

        Assert.Throws<ArgumentException>(() =>
            InstallConfigurator.Configure(installDir, pawnIoDir, "auto", applyProtectedAcl: false));
        Assert.Throws<InvalidDataException>(() =>
            InstallConfigurator.Configure(installDir, pawnIoDir, "readonly", applyProtectedAcl: false));
    }

    [Fact]
    public void Protected_sddl_matches_security_requirements()
    {
        if (!OperatingSystem.IsWindows()) return;
        var security = new DirectorySecurity();
        security.SetSecurityDescriptorSddlForm(InstallConfigurator.ProtectedDirectorySddl);
        Assert.True(security.AreAccessRulesProtected);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // best-effort temp cleanup
        }
    }
}
