using ThinkFan.Service;
using Xunit;

namespace ThinkFan.Service.Tests;

public sealed class LinuxInstallConfiguratorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"thinkfan-lincfg-{Guid.NewGuid():N}");

    public LinuxInstallConfiguratorTests()
    {
        Directory.CreateDirectory(_root);
    }

    [Fact]
    public void Reads_dmi_model_and_bios_and_writes_linux_config()
    {
        var dmiDir = Path.Combine(_root, "dmi");
        Directory.CreateDirectory(dmiDir);
        File.WriteAllText(Path.Combine(dmiDir, "product_name"), "21M7CTO1WW\n");
        File.WriteAllText(Path.Combine(dmiDir, "bios_version"), "R2JET48W (1.25 )\n");

        var (model, bios) = LinuxDmiReader.Read(dmiDir);
        TargetIdentity.RequireMatch(model, bios);

        var passwd = Path.Combine(_root, "passwd");
        File.WriteAllText(passwd, "root:x:0:0:root:/root:/bin/bash\nalice:x:1000:1001:Alice:/home/alice:/bin/bash\n");

        var cfgDir = Path.Combine(_root, "etc-thinkfan");
        var modprobe = Path.Combine(_root, "modprobe.d", "thinkpad_acpi.conf");

        LinuxInstallConfigurator.Configure(
            cfgDir,
            "live",
            clientUserOrUid: "alice",
            writeModprobe: true,
            modprobePath: modprobe,
            applyUnixPermissions: false,
            passwdPath: passwd);

        Assert.Equal("live", File.ReadAllText(Path.Combine(cfgDir, "control.mode")));
        Assert.Equal("1000", File.ReadAllText(Path.Combine(cfgDir, "client.uid")));
        Assert.Equal("1001", File.ReadAllText(Path.Combine(cfgDir, "client.gid")));
        Assert.Equal(LinuxInstallConfigurator.ModprobeContent, File.ReadAllText(modprobe));
    }

    [Fact]
    public void Rejects_invalid_mode_and_unknown_user()
    {
        var passwd = Path.Combine(_root, "passwd");
        File.WriteAllText(passwd, "root:x:0:0:root:/root:/bin/bash\n");
        var cfgDir = Path.Combine(_root, "etc-thinkfan");

        Assert.Throws<ArgumentException>(() =>
            LinuxInstallConfigurator.Configure(cfgDir, "auto", "root", applyUnixPermissions: false, passwdPath: passwd));

        Assert.Throws<InvalidOperationException>(() =>
            LinuxInstallConfigurator.Configure(cfgDir, "readonly", "nobody_here", applyUnixPermissions: false, passwdPath: passwd));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch
        {
            // best-effort temp cleanup
        }
    }
}
