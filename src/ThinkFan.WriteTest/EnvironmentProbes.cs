using System.Diagnostics;
using System.Security.Principal;

namespace ThinkFan.WriteTest;

/// <summary>Finds processes by name, injectable so preflight can be tested without TPFanControl installed.</summary>
public interface IProcessLister
{
    /// <summary>
    /// Names of running processes whose name starts with <paramref name="namePrefix"/>
    /// (case-insensitive, without the <c>.exe</c> suffix match being required).
    /// </summary>
    IReadOnlyList<string> FindByPrefix(string namePrefix);
}

/// <summary>Real process table via <see cref="Process.GetProcesses"/>.</summary>
public sealed class ProcessLister : IProcessLister
{
    /// <inheritdoc />
    public IReadOnlyList<string> FindByPrefix(string namePrefix)
    {
        var matches = new List<string>();

        foreach (var process in Process.GetProcesses())
        {
            try
            {
                var name = process.ProcessName;
                if (name.StartsWith(namePrefix, StringComparison.OrdinalIgnoreCase))
                    matches.Add(name);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // A process that exited between enumeration and the name read: not a conflict.
            }
            finally
            {
                process.Dispose();
            }
        }

        return matches;
    }
}

/// <summary>Elevation probe, injectable for tests (which must never require an admin shell).</summary>
public interface IElevationCheck
{
    /// <summary>True when the current process is running with administrator rights.</summary>
    bool IsElevated();
}

/// <summary>
/// Real elevation check. The EC is only writable through PawnIO when the process is elevated;
/// without this the test would fail confusingly at the first write (or, worse, at a random later one).
/// </summary>
public sealed class WindowsElevationCheck : IElevationCheck
{
    /// <inheritdoc />
    public bool IsElevated()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return false;
        }
    }
}
