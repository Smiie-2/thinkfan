using System.Globalization;
using System.Runtime.Versioning;
using System.Text;
using ThinkFan.Ipc;

namespace ThinkFan.Service;

/// <summary>
/// Writes <c>/etc/thinkfan/{control.mode,client.uid,client.gid}</c> and optional
/// <c>/etc/modprobe.d/thinkpad_acpi.conf</c> during Linux installation.
/// </summary>
public static class LinuxInstallConfigurator
{
    public const string DefaultConfigDir = "/etc/thinkfan";
    public const string DefaultModprobePath = "/etc/modprobe.d/thinkpad_acpi.conf";
    public const string ModprobeContent = "options thinkpad_acpi fan_control=1\n";

    public static void Configure(
        string configDir,
        string mode,
        string? clientUserOrUid = null,
        bool writeModprobe = false,
        string? modprobePath = null,
        bool applyUnixPermissions = true,
        string? passwdPath = null)
    {
        if (mode is not ("live" or "readonly"))
        {
            throw new ArgumentException("Control mode must be 'live' or 'readonly'.", nameof(mode));
        }

        var fullConfigDir = Path.GetFullPath(configDir);
        RejectSymlinkHierarchy(fullConfigDir);
        Directory.CreateDirectory(fullConfigDir);

        var (uid, gid) = ResolveClientIdentity(clientUserOrUid, passwdPath ?? "/etc/passwd");

        var modePath = Path.Combine(fullConfigDir, "control.mode");
        var uidPath = Path.Combine(fullConfigDir, "client.uid");
        var gidPath = Path.Combine(fullConfigDir, "client.gid");

        RejectSymlinkFile(modePath);
        RejectSymlinkFile(uidPath);
        RejectSymlinkFile(gidPath);

        File.WriteAllText(modePath, mode, Encoding.ASCII);
        File.WriteAllText(uidPath, uid.ToString(CultureInfo.InvariantCulture), Encoding.ASCII);
        File.WriteAllText(gidPath, gid.ToString(CultureInfo.InvariantCulture), Encoding.ASCII);

        if (writeModprobe)
        {
            var effectiveModprobe = Path.GetFullPath(modprobePath ?? DefaultModprobePath);
            var modprobeDir = Path.GetDirectoryName(effectiveModprobe)!;
            RejectSymlinkHierarchy(modprobeDir);
            Directory.CreateDirectory(modprobeDir);
            RejectSymlinkFile(effectiveModprobe);
            File.WriteAllText(effectiveModprobe, ModprobeContent, Encoding.ASCII);

            if (applyUnixPermissions && OperatingSystem.IsLinux())
            {
                ApplyRootReadOnlyFileMode(effectiveModprobe);
            }
        }

        if (applyUnixPermissions && OperatingSystem.IsLinux())
        {
            ApplyRootDirectoryMode(fullConfigDir);
            ApplyRootReadOnlyFileMode(modePath);
            ApplyRootReadOnlyFileMode(uidPath);
            ApplyRootReadOnlyFileMode(gidPath);
        }
    }

    public static (uint Uid, uint Gid) ResolveClientIdentity(string? clientUserOrUid, string passwdPath = "/etc/passwd")
    {
        var candidate = clientUserOrUid?.Trim();
        if (string.IsNullOrWhiteSpace(candidate))
        {
            candidate = Environment.GetEnvironmentVariable("SUDO_USER");
        }

        if (string.IsNullOrWhiteSpace(candidate))
        {
            var pkexecUid = Environment.GetEnvironmentVariable("PKEXEC_UID");
            if (!string.IsNullOrWhiteSpace(pkexecUid))
            {
                candidate = pkexecUid.Trim();
            }
        }

        if (string.IsNullOrWhiteSpace(candidate))
        {
            if (OperatingSystem.IsLinux())
            {
                return (UnixPeerCredentials.GetCurrentUid(), UnixPeerCredentials.GetCurrentGid());
            }

            throw new InvalidOperationException("Could not determine target Linux client user or UID.");
        }

        if (uint.TryParse(candidate, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numericUid))
        {
            if (TryLookupPasswdByUid(passwdPath, numericUid, out var foundGid))
            {
                return (numericUid, foundGid);
            }

            return (numericUid, numericUid);
        }

        if (TryLookupPasswdByName(passwdPath, candidate, out var uid, out var gid))
        {
            return (uid, gid);
        }

        throw new InvalidOperationException($"Linux user '{candidate}' was not found in '{passwdPath}'.");
    }

    private static bool TryLookupPasswdByName(string passwdPath, string username, out uint uid, out uint gid)
    {
        uid = 0;
        gid = 0;
        if (!File.Exists(passwdPath)) return false;

        foreach (var line in File.ReadLines(passwdPath))
        {
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith('#')) continue;
            var parts = line.Split(':');
            if (parts.Length >= 4 &&
                string.Equals(parts[0], username, StringComparison.Ordinal) &&
                uint.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out uid) &&
                uint.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out gid))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryLookupPasswdByUid(string passwdPath, uint targetUid, out uint gid)
    {
        gid = 0;
        if (!File.Exists(passwdPath)) return false;

        foreach (var line in File.ReadLines(passwdPath))
        {
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith('#')) continue;
            var parts = line.Split(':');
            if (parts.Length >= 4 &&
                uint.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var uid) &&
                uid == targetUid &&
                uint.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out gid))
            {
                return true;
            }
        }

        return false;
    }

    [SupportedOSPlatform("linux")]
    private static void ApplyRootDirectoryMode(string dirPath)
    {
        UnixPeerCredentials.SetOwner(dirPath, 0, 0);
        File.SetUnixFileMode(dirPath,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
            UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
            UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
    }

    [SupportedOSPlatform("linux")]
    private static void ApplyRootReadOnlyFileMode(string filePath)
    {
        UnixPeerCredentials.SetOwner(filePath, 0, 0);
        File.SetUnixFileMode(filePath,
            UnixFileMode.UserRead | UnixFileMode.UserWrite |
            UnixFileMode.GroupRead |
            UnixFileMode.OtherRead);
    }

    private static void RejectSymlinkHierarchy(string dirPath)
    {
        for (var dir = new DirectoryInfo(dirPath); dir is not null; dir = dir.Parent)
        {
            if (dir.Exists && dir.LinkTarget is not null)
            {
                throw new IOException($"Refusing symlink directory in config path: {dir.FullName}");
            }
        }
    }

    private static void RejectSymlinkFile(string filePath)
    {
        if (File.Exists(filePath) && new FileInfo(filePath).LinkTarget is not null)
        {
            throw new IOException($"Refusing symlink file: {filePath}");
        }
    }
}
