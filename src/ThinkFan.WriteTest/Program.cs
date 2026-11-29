using System.Management;
using ThinkFan.Core.Hardware;
using ThinkFan.WriteTest;

// ThinkFan.WriteTest — a guarded one-shot fan write test.
//
// Run it elevated, with TPFanControl closed and nothing gaming, on the ThinkPad. It writes two
// known levels and hands the fan back to the BIOS; it never writes any other value. This file is
// deliberately thin: all logic lives in WriteTestRunner, which the test suite drives against a
// simulated EC.
//
// Exit codes: 0 = report written (whatever the verdict), 1 = bad arguments.

var parsed = CommandLine.Parse(args);

if (parsed.ShowHelp)
{
    Console.WriteLine(CommandLine.Usage);
    return 0;
}

if (parsed.Error is { } error)
{
    Console.Error.WriteLine($"error: {error}");
    Console.Error.WriteLine(CommandLine.Usage);
    return 1;
}

// The runner only reaches hardware through the injected candidates; the tests pass a fake instead.
var runner = new WriteTestRunner(
    WriteTestTransportCandidate.CreateDefault(),
    parsed.Options!,
    new SystemWriteTestClock(),
    new WindowsElevationCheck(),
    new ProcessLister(),
    new WmiMachineInfoSource(),
    new ConsoleConfirmationPrompt(),
    message => Console.WriteLine(message));

// Safety: the fan goes back to the BIOS on Ctrl+C and on any exit path, through the same latched
// controller the runner calls from its finally block. Installing these before Run() means a signal
// during the very first step still hands back.
Console.CancelKeyPress += (_, eventArgs) =>
{
    Console.WriteLine();
    Console.WriteLine("Ctrl+C: handing the fan back to the BIOS before exiting...");

    var confirmed = runner.HandBack?.Ensure() ?? false;
    Console.WriteLine(confirmed
        ? "Hand-back confirmed (0x80)."
        : "Hand-back could not be confirmed; 0x80 is the firmware default, so the BIOS still owns the fan.");

    eventArgs.Cancel = false;   // let the process exit; no report is written on this path
};

AppDomain.CurrentDomain.ProcessExit += (_, _) => runner.HandBack?.Ensure();

var report = runner.Run();
var (jsonPath, zipPath) = ReportWriter.Write(report, Environment.CurrentDirectory);

foreach (var line in report.Summary) Console.WriteLine(line);

Console.WriteLine();
Console.WriteLine($"Wrote {jsonPath}");
Console.WriteLine($"Wrote {zipPath}");
Console.WriteLine();
Console.WriteLine("Send write-test-report.zip back. The fan is in BIOS mode (0x80).");
return 0;

/// <summary>Argument parsing, kept out of the way so the entry point stays readable.</summary>
internal static class CommandLine
{
    public const string Usage =
        "usage: ThinkFan.WriteTest [--yes] [--both-fans]\n" +
        "  --yes        skip the interactive YES confirmation (scripted runs only)\n" +
        "  --both-fans  write the level to both fan legs instead of fan 1 only";

    public static ParsedCommandLine Parse(string[] args)
    {
        var assumeYes = false;
        var bothFans = false;

        foreach (var arg in args)
        {
            switch (arg)
            {
                case "--yes" or "-y":
                    assumeYes = true;
                    break;
                case "--both-fans":
                    bothFans = true;
                    break;
                case "--help" or "-h" or "/?":
                    return new ParsedCommandLine(null, ShowHelp: true, null);
                default:
                    return new ParsedCommandLine(null, ShowHelp: false, $"unknown argument '{arg}'");
            }
        }

        var options = new WriteTestOptions
        {
            AssumeYes = assumeYes,
            FanOptions = new ThinkPadFanOptions
            {
                // Single fan is the SPEC default for the E14 Gen 6. --both-fans mirrors the write to
                // fan 2, which is what TPFC 2.3.3 does unconditionally (fanstuff.cpp:431-462).
                SingleFan = !bothFans,
            },
        };

        return new ParsedCommandLine(options, ShowHelp: false, null);
    }
}

/// <summary>The result of parsing the command line.</summary>
/// <param name="Options">Valid options, or null on error/help.</param>
/// <param name="ShowHelp">True when help was asked for.</param>
/// <param name="Error">Parse error, or null.</param>
internal sealed record ParsedCommandLine(WriteTestOptions? Options, bool ShowHelp, string? Error);

/// <summary>Console YES confirmation; anything other than YES refuses.</summary>
internal sealed class ConsoleConfirmationPrompt : IConfirmationPrompt
{
    public bool Confirm(string message)
    {
        Console.WriteLine(message);
        Console.Write("> ");

        var answer = Console.ReadLine()?.Trim();

        return string.Equals(answer, "YES", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>WMI model/BIOS, read exactly as Probe/Program.cs reads it.</summary>
internal sealed class WmiMachineInfoSource : IMachineInfoSource
{
    public MachineInfo Read()
    {
        var errors = new List<string>();
        string? model = null;
        string? biosVersion = null;

        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Model FROM Win32_ComputerSystem");
            using var results = searcher.Get();
            model = results.Cast<ManagementObject>().FirstOrDefault()?["Model"]?.ToString();
        }
        catch (Exception ex)
        {
            errors.Add($"Win32_ComputerSystem: {ex.GetType().Name}: {ex.Message}");
        }

        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT SMBIOSBIOSVersion FROM Win32_BIOS");
            using var results = searcher.Get();
            biosVersion = results.Cast<ManagementObject>().FirstOrDefault()?["SMBIOSBIOSVersion"]?.ToString();
        }
        catch (Exception ex)
        {
            errors.Add($"Win32_BIOS: {ex.GetType().Name}: {ex.Message}");
        }

        return new MachineInfo(model, biosVersion, errors);
    }
}
