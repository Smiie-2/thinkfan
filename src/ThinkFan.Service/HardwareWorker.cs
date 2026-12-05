using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using ThinkFan.Core.Ec;
using ThinkFan.Core.Hardware;
using ThinkFan.Ipc;

namespace ThinkFan.Service;

[SupportedOSPlatform("windows")]
internal sealed class HardwareWorker(IHostApplicationLifetime lifetime, ILogger<HardwareWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        try
        {
            TargetIdentity.RequireMatch(ReadWmi("Win32_ComputerSystem", "Model"), ReadWmi("Win32_BIOS", "SMBIOSBIOSVersion"));
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "ThinkFan");
            if (!Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory).Equals(root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("ThinkFan must be installed in Program Files by Install.ps1.");
            var drive = new DirectoryInfo(Path.GetPathRoot(root)!);
            for (var dir = new DirectoryInfo(root); dir.FullName != drive.FullName; dir = dir.Parent!)
                RejectLink(dir);
            var installed = new DirectoryInfo(root);
            var rootAcl = installed.GetAccessControl();
            if (!rootAcl.AreAccessRulesProtected) throw new InvalidOperationException("ThinkFan install ACL is not protected.");
            RequireProtected(rootAcl);

            var sid = new SecurityIdentifier(File.ReadAllText(ProtectedFile("client.sid")).Trim());
            var mode = File.ReadAllText(ProtectedFile("control.mode")).Trim();
            var options = mode switch { "live" => new ServiceOptions(true), "readonly" => new ServiceOptions(),
                _ => throw new InvalidDataException("Invalid ThinkFan control.mode.") };
            var dll = ProtectedFile("PawnIOLib.dll");
            var module = ProtectedFile(PawnIoPortIo.AcpiEcModule);
            // Reserve the production endpoint before opening PawnIO. No environment/path override.
            await using var pipe = LocalServicePipe.Create(sid);
            NativeLibrary.SetDllImportResolver(typeof(PawnIoPortIo).Assembly, (name, assembly, _) =>
                name == "PawnIOLib.dll"
                    ? NativeLibrary.Load(dll, assembly, DllImportSearchPath.UseDllDirectoryForDependencies | DllImportSearchPath.System32)
                    : IntPtr.Zero);

            using var ports = new PawnIoPortIo(EcPortLayout.Type2Classic, module, PawnIoPortIo.AcpiEcModuleSha256);
            using var transport = new AcpiEcTransport(ports, new EcTransportOptions
            {
                Layouts = [EcPortLayout.Type2Classic], RequireOutputBufferFull = false,
                FlagTimeout = TimeSpan.FromMilliseconds(250), MutexTimeout = TimeSpan.FromMilliseconds(500),
                PollInterval = TimeSpan.FromMilliseconds(1),
            }, new EcMutexGate([@"Global\Access_EC", @"Global\Access_Thinkpad_EC", "Access_Thinkpad_EC"]));
            transport.Open();
            using var fan = ReleaseEcTransport.CreateFan(transport, options.EnableWrites);
            void Report(string notice) => log.LogWarning("{Notice}", notice);
            await new PipeWorker(new FanSession(fan, options, DetectConflict, Report), options, Report).RunAsync(pipe, stop);

            string ProtectedFile(string name)
            {
                var file = new FileInfo(Path.Combine(root, name));
                RejectLink(file);
                RequireProtected(file.GetAccessControl());
                return file.FullName;
            }
        }
        catch (Exception ex)
        {
            log.LogError(ex, "ThinkFan could not run. No control session is available.");
            Environment.ExitCode = 1;
            lifetime.StopApplication();
        }
    }

    private static string? ReadWmi(string table, string property)
    {
        using var search = new ManagementObjectSearcher($"SELECT {property} FROM {table}");
        using var rows = search.Get();
        var instances = rows.Cast<ManagementObject>().ToArray();
        try { return instances.Length == 1 ? instances[0][property]?.ToString() : null; }
        finally { foreach (var row in instances) row.Dispose(); }
    }

    private static string? DetectConflict()
    {
        var processes = Process.GetProcesses();
        try
        {
            foreach (var process in processes)
            {
                string name;
                try { name = process.ProcessName; }
                catch (InvalidOperationException) { continue; } // Process exited after enumeration.
                if (TargetIdentity.IsFanTool(name)) return $"Conflicting fan tool running: {name}. Exit it before using ThinkFan.";
            }
            return null;
        }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    private static void RejectLink(FileSystemInfo item)
    {
        if (!item.Exists || (item.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"Missing or reparse-point install path: {item.FullName}");
    }

    private static void RequireProtected(FileSystemSecurity acl)
    {
        var owner = (SecurityIdentifier?)acl.GetOwner(typeof(SecurityIdentifier));
        if (owner is null || !Privileged(owner)) throw new UnauthorizedAccessException("Install owner must be SYSTEM or Administrators.");
        const FileSystemRights unsafeRights = FileSystemRights.WriteData | FileSystemRights.AppendData |
            FileSystemRights.WriteAttributes | FileSystemRights.WriteExtendedAttributes | FileSystemRights.Delete |
            FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;
        foreach (FileSystemAccessRule rule in acl.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            if (rule.AccessControlType == AccessControlType.Allow && !Privileged((SecurityIdentifier)rule.IdentityReference) &&
                (((int)rule.FileSystemRights & (unchecked((int)0x50000000) | (int)unsafeRights)) != 0))
                throw new UnauthorizedAccessException("ThinkFan files must not be writable by ordinary users.");
    }

    private static bool Privileged(SecurityIdentifier sid) => sid.IsWellKnown(WellKnownSidType.LocalSystemSid) ||
        sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid);
}
