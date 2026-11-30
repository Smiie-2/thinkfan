using System.Management;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using ThinkFan.Core.Hardware;

namespace ThinkFan.Service;

/// <summary>
/// Stages PawnIOLib.dll, verifies the bundled LpcACPIEC.bin hash, writes client.sid and control.mode,
/// and applies the protected Administrators/SYSTEM ACL required by <see cref="HardwareWorker"/>.
/// Used during installation instead of PowerShell scripts.
/// </summary>
[SupportedOSPlatform("windows")]
public static class InstallConfigurator
{
    public const string ProtectedDirectorySddl =
        "O:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;0x1200a9;;;BU)";

    public static void Configure(
        string installRoot,
        string pawnIoDir,
        string mode,
        string? clientAccount = null,
        bool applyProtectedAcl = true,
        string? expectedModuleSha256 = null,
        Func<string?>? resolveInteractiveSid = null)
    {
        if (mode is not ("live" or "readonly"))
        {
            throw new ArgumentException("Control mode must be 'live' or 'readonly'.", nameof(mode));
        }

        var rootDir = new DirectoryInfo(Path.TrimEndingDirectorySeparator(Path.GetFullPath(installRoot)));
        var drive = new DirectoryInfo(Path.GetPathRoot(rootDir.FullName)!);
        for (var dir = rootDir; dir is not null && dir.FullName != drive.FullName; dir = dir.Parent)
        {
            if (!dir.Exists || (dir.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException($"Missing or reparse-point install path: {dir.FullName}");
            }
        }

        var modulePath = Path.Combine(rootDir.FullName, PawnIoPortIo.AcpiEcModule);
        RejectReparseOrMissingFile(modulePath);
        var requiredHash = expectedModuleSha256 ?? PawnIoPortIo.AcpiEcModuleSha256;
        var moduleHash = Sha256Hex(modulePath);
        if (!string.Equals(moduleHash, requiredHash, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                $"{PawnIoPortIo.AcpiEcModule} SHA-256 ({moduleHash}) does not match expected {requiredHash}.");
        }

        var pawnIoRoot = new DirectoryInfo(Path.TrimEndingDirectorySeparator(Path.GetFullPath(pawnIoDir)));
        if (!pawnIoRoot.Exists || (pawnIoRoot.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new IOException($"Missing or reparse-point PawnIO directory: {pawnIoRoot.FullName}");
        }

        var sourceDll = Path.Combine(pawnIoRoot.FullName, "PawnIOLib.dll");
        RejectReparseOrMissingFile(sourceDll);
        var sourceDllHash = Sha256Hex(sourceDll);
        var destDll = Path.Combine(rootDir.FullName, "PawnIOLib.dll");
        CopyRegularBytes(sourceDll, destDll);
        if (!string.Equals(Sha256Hex(destDll), sourceDllHash, StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException("PawnIOLib.dll changed while staging.");
        }

        var sid = resolveInteractiveSid?.Invoke() ?? ResolveClientSid(clientAccount);
        var clientSidPath = Path.Combine(rootDir.FullName, "client.sid");
        var controlModePath = Path.Combine(rootDir.FullName, "control.mode");
        File.WriteAllText(clientSidPath, sid, Encoding.ASCII);
        File.WriteAllText(controlModePath, mode, Encoding.ASCII);

        if (applyProtectedAcl)
        {
            ApplyDirectorySecurity(rootDir);
            foreach (var file in new[] { modulePath, destDll, clientSidPath, controlModePath })
            {
                SetAdminOwnerAndProtectedAcl(new FileInfo(file));
            }
        }
    }

    public static string ResolveClientSid(string? clientAccount)
    {
        if (!string.IsNullOrWhiteSpace(clientAccount))
        {
            return TranslateAccountToSid(clientAccount);
        }

        try
        {
            using var search = new ManagementObjectSearcher("SELECT UserName FROM Win32_ComputerSystem");
            using var rows = search.Get();
            foreach (var row in rows.Cast<ManagementObject>())
            {
                using (row)
                {
                    var interactiveUser = row["UserName"]?.ToString();
                    if (!string.IsNullOrWhiteSpace(interactiveUser))
                    {
                        return TranslateAccountToSid(interactiveUser);
                    }
                }
            }
        }
        catch
        {
            // Fall back to the current identity if WMI interactive lookup is unavailable.
        }

        using var identity = WindowsIdentity.GetCurrent();
        return identity.User?.Value
            ?? throw new InvalidOperationException("Could not determine client Windows SID.");
    }

    private static string TranslateAccountToSid(string accountName)
    {
        var sid = (SecurityIdentifier)new NTAccount(accountName).Translate(typeof(SecurityIdentifier));
        return sid.Value;
    }

    private static void ApplyDirectorySecurity(DirectoryInfo dir)
    {
        var security = new DirectorySecurity();
        security.SetSecurityDescriptorSddlForm(ProtectedDirectorySddl);
        dir.SetAccessControl(security);
    }

    private static void SetAdminOwnerAndProtectedAcl(FileInfo file)
    {
        var security = new FileSecurity();
        security.SetSecurityDescriptorSddlForm("O:BAD:P(A;;FA;;;SY)(A;;FA;;;BA)(A;;0x1200a9;;;BU)");
        file.SetAccessControl(security);
    }

    private static void CopyRegularBytes(string from, string to)
    {
        RejectReparseOrMissingFile(from);
        if (File.Exists(to) && (File.GetAttributes(to) & FileAttributes.ReparsePoint) != 0)
        {
            throw new IOException($"Refusing reparse-point target: {to}");
        }

        var bytes = File.ReadAllBytes(from);
        File.WriteAllBytes(to, bytes);
    }

    private static void RejectReparseOrMissingFile(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new IOException($"Missing or reparse-point file: {path}");
        }
    }

    internal static string Sha256Hex(string path)
    {
        using var stream = File.OpenRead(path);
        var hash = SHA256.HashData(stream);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
