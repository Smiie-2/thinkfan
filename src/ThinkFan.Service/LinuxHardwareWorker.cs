using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using ThinkFan.Core.Hardware;
using ThinkFan.Ipc;

namespace ThinkFan.Service;

[SupportedOSPlatform("linux")]
internal sealed class LinuxHardwareWorker(IHostApplicationLifetime lifetime, ILogger<LinuxHardwareWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        try
        {
            if (UnixPeerCredentials.GetCurrentUid() != 0)
            {
                throw new UnauthorizedAccessException("ThinkFan.Service on Linux must run as root.");
            }

            var (model, bios) = LinuxDmiReader.Read();
            TargetIdentity.RequireMatch(model, bios);

            var configDir = LinuxInstallConfigurator.DefaultConfigDir;
            RequireProtectedDirectory(configDir);

            var modePath = RequireProtectedFile(Path.Combine(configDir, "control.mode"));
            var uidPath = RequireProtectedFile(Path.Combine(configDir, "client.uid"));
            var gidPath = RequireProtectedFile(Path.Combine(configDir, "client.gid"));

            var mode = File.ReadAllText(modePath).Trim();
            var options = mode switch
            {
                "live" => new ServiceOptions(EnableWrites: true),
                "readonly" => new ServiceOptions(EnableWrites: false),
                _ => throw new InvalidDataException("Invalid /etc/thinkfan/control.mode."),
            };

            if (!uint.TryParse(File.ReadAllText(uidPath).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var clientUid))
            {
                throw new InvalidDataException("Invalid /etc/thinkfan/client.uid.");
            }

            if (!uint.TryParse(File.ReadAllText(gidPath).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var clientGid))
            {
                throw new InvalidDataException("Invalid /etc/thinkfan/client.gid.");
            }

            if (options.EnableWrites && !ThinkPadAcpiFan.IsFanControlEnabled())
            {
                throw new InvalidOperationException(
                    "thinkpad_acpi fan_control=1 is not enabled. Create /etc/modprobe.d/thinkpad_acpi.conf with " +
                    "'options thinkpad_acpi fan_control=1' and reload thinkpad_acpi (or reboot).");
            }

            var allowedUids = new HashSet<uint> { clientUid, 0 };
            await using var server = UnixSocketIpcServer.Create(
                UnixSocketIpcTransport.DefaultSocketPath,
                allowedUids,
                socketMode: UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.GroupWrite,
                groupId: clientGid,
                lockPath: UnixSocketIpcTransport.DefaultLockPath);

            using var fan = new ThinkPadAcpiFan(new ThinkPadAcpiOptions
            {
                EnableWrites = options.EnableWrites,
                AllowFullSpeedLevel = true,
                KernelWatchdogSeconds = (int)Math.Ceiling(options.KernelWatchdogTimeout.TotalSeconds),
            });

            // Confirm procfs/hwmon telemetry works before serving clients.
            _ = fan.ReadSnapshot();

            void Report(string notice) => log.LogWarning("{Notice}", notice);
            await new PipeWorker(new FanSession(fan, options, DetectConflict, Report), options, Report).RunAsync(server, stop);
        }
        catch (Exception ex)
        {
            log.LogError(ex, "ThinkFan could not run on Linux. No control session is available.");
            Environment.ExitCode = 1;
            lifetime.StopApplication();
        }
    }

    private static string? DetectConflict()
    {
        var selfPid = Environment.ProcessId;
        var processes = Process.GetProcesses();
        try
        {
            foreach (var process in processes)
            {
                if (process.Id == selfPid) continue;
                string name;
                try { name = process.ProcessName; }
                catch (InvalidOperationException) { continue; }
                if (TargetIdentity.IsLinuxFanTool(name))
                {
                    return $"Conflicting fan tool running: {name}. Stop it before using ThinkFan.";
                }
            }

            return null;
        }
        finally
        {
            foreach (var process in processes) process.Dispose();
        }
    }

    private static void RequireProtectedDirectory(string dirPath)
    {
        var dir = new DirectoryInfo(dirPath);
        if (!dir.Exists || dir.LinkTarget is not null)
        {
            throw new IOException($"Missing or symlink config directory: {dirPath}");
        }

        for (var cur = dir; cur is not null; cur = cur.Parent)
        {
            if (cur.LinkTarget is not null)
            {
                throw new IOException($"Symlink in config path: {cur.FullName}");
            }
        }

        var mode = File.GetUnixFileMode(dirPath);
        if ((mode & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) != 0)
        {
            throw new UnauthorizedAccessException($"Config directory must not be group/world writable: {dirPath}");
        }
    }

    private static string RequireProtectedFile(string filePath)
    {
        var file = new FileInfo(filePath);
        if (!file.Exists || file.LinkTarget is not null)
        {
            throw new IOException($"Missing or symlink config file: {filePath}");
        }

        var mode = File.GetUnixFileMode(filePath);
        if ((mode & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) != 0)
        {
            throw new UnauthorizedAccessException($"Config file must not be group/world writable: {filePath}");
        }

        return file.FullName;
    }
}
