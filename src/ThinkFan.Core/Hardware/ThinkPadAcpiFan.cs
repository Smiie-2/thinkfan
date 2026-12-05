using System.Globalization;
using System.Text;
using ThinkFan.Core.Ec;

namespace ThinkFan.Core.Hardware;

/// <summary>
/// Linux <c>thinkpad_acpi</c> implementation of <see cref="IFanHardware"/>.
/// Reads fan state from <c>/proc/acpi/ibm/fan</c> and temperatures from <c>thinkpad</c> hwmon
/// (with <c>/proc/acpi/ibm/thermal</c> fallback), enforces the strict level allowlist
/// (<c>0–7</c>, <c>0x40</c>, <c>0x80</c>), verifies read-back after every write, and arms the
/// kernel <c>watchdog</c> while ThinkFan holds non-BIOS control.
/// </summary>
public sealed class ThinkPadAcpiFan : IFanHardware
{
    private readonly ThinkPadAcpiOptions _options;
    private readonly object _sync = new();
    private bool _disposed;

    public ThinkPadAcpiFan(ThinkPadAcpiOptions? options = null)
    {
        _options = options ?? new ThinkPadAcpiOptions();
    }

    /// <inheritdoc />
    public string Name => "Linux:thinkpad_acpi";

    /// <summary>
    /// Checks whether <c>thinkpad_acpi</c> was loaded with <c>fan_control=1</c> (either via
    /// <c>/sys/module/thinkpad_acpi/parameters/fan_control</c> or the <c>commands:</c> line in
    /// <c>/proc/acpi/ibm/fan</c>).
    /// </summary>
    public static bool IsFanControlEnabled(
        string moduleParamPath = "/sys/module/thinkpad_acpi/parameters/fan_control",
        string fanProcPath = "/proc/acpi/ibm/fan")
    {
        try
        {
            if (File.Exists(moduleParamPath))
            {
                var param = File.ReadAllText(moduleParamPath).Trim();
                if (param.Equals("Y", StringComparison.OrdinalIgnoreCase) ||
                    param.Equals("1", StringComparison.Ordinal) ||
                    param.Equals("true", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                if (param.Equals("N", StringComparison.OrdinalIgnoreCase) ||
                    param.Equals("0", StringComparison.Ordinal) ||
                    param.Equals("false", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            if (File.Exists(fanProcPath))
            {
                var text = File.ReadAllText(fanProcPath);
                foreach (var line in text.Split('\n'))
                {
                    if (line.TrimStart().StartsWith("commands:", StringComparison.OrdinalIgnoreCase))
                    {
                        return line.Contains("level <level>", StringComparison.OrdinalIgnoreCase);
                    }
                }
            }
        }
        catch
        {
            // Treat unreadable module state as disabled.
        }

        return false;
    }

    /// <inheritdoc />
    public EcSnapshot ReadSnapshot()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var (control, rpm) = ReadFanProc();
        var temperatures = ReadTemperatures();
        return new EcSnapshot(control, null, rpm, temperatures);
    }

    /// <inheritdoc />
    public FanLevel ReadControl()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return ReadFanProc().Control;
    }

    /// <inheritdoc />
    public void SetControl(FanLevel level)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!_options.EnableWrites)
        {
            throw new InvalidOperationException("EC write is outside the release allowlist (writes disabled).");
        }

        if (level.IsFullSpeed && !_options.AllowFullSpeedLevel)
        {
            throw new ArgumentOutOfRangeException(nameof(level), level.Value,
                "Level 0x40 (64) is disabled unless AllowFullSpeedLevel is set.");
        }

        if (level.Raw is not ((<= 7) or 0x40 or 0x80))
        {
            throw new InvalidOperationException($"Fan level 0x{level.Raw:X2} is outside the allowlist.");
        }

        var command = FormatLevelCommand(level);
        WriteCommand(command);

        var readBack = ReadControl();
        if (readBack != level)
        {
            throw new EcTransportException(
                $"thinkpad_acpi did not accept '{command}' (read back {readBack}).",
                EcRegisters.FanControl, "write-verify");
        }

        if (!level.IsBiosAuto && _options.KernelWatchdogSeconds > 0)
        {
            TryWriteWatchdog(_options.KernelWatchdogSeconds);
        }
        else if (level.IsBiosAuto)
        {
            TryWriteWatchdog(0);
        }
    }

    /// <inheritdoc />
    public bool HandToBios()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!_options.EnableWrites)
        {
            return false;
        }

        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                WriteCommand("level auto");
                if (ReadControl().IsBiosAuto)
                {
                    TryWriteWatchdog(0);
                    return true;
                }
            }
            catch
            {
                // Retry up to 3 times; caller handles unconfirmed restore.
            }
        }

        return false;
    }

    /// <inheritdoc />
    public T RunExclusive<T>(Func<T> operation)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        lock (_sync)
        {
            return operation();
        }
    }

    /// <inheritdoc />
    public void RefreshWatchdog(TimeSpan timeout)
    {
        if (_disposed || !_options.EnableWrites)
        {
            return;
        }

        var seconds = Math.Clamp((int)Math.Ceiling(timeout.TotalSeconds), 1, 120);
        TryWriteWatchdog(seconds);
    }

    /// <inheritdoc />
    public void DisarmWatchdog()
    {
        if (_disposed || !_options.EnableWrites)
        {
            return;
        }

        TryWriteWatchdog(0);
    }

    internal static string FormatLevelCommand(FanLevel level) => level.Raw switch
    {
        0x80 => "level auto",
        0x40 => "level disengaged",
        <= 7 => $"level {level.Raw}",
        _ => throw new InvalidOperationException($"Fan level 0x{level.Raw:X2} is outside the allowlist."),
    };

    private (FanLevel Control, int Rpm) ReadFanProc()
    {
        string content;
        try
        {
            content = File.ReadAllText(_options.FanProcPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new EcTransportException($"Failed to read '{_options.FanProcPath}': {ex.Message}",
                EcRegisters.FanControl, "proc-read", ex);
        }

        FanLevel? control = null;
        int? rpm = null;

        foreach (var rawLine in content.Split('\n'))
        {
            var colon = rawLine.IndexOf(':');
            if (colon < 0) continue;

            var key = rawLine[..colon].Trim();
            var value = rawLine[(colon + 1)..].Trim();

            if (key.Equals("level", StringComparison.OrdinalIgnoreCase))
            {
                control = ParseLevel(value);
            }
            else if (key.Equals("speed", StringComparison.OrdinalIgnoreCase))
            {
                if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedRpm))
                {
                    rpm = parsedRpm is >= 0 and <= EcRegisters.MaxPlausibleRpm ? parsedRpm : -1;
                }
            }
        }

        if (control is null || rpm is null)
        {
            throw new EcTransportException(
                $"Incomplete data in '{_options.FanProcPath}' (level={control?.ToString() ?? "missing"}, speed={rpm?.ToString() ?? "missing"}).",
                EcRegisters.FanControl, "proc-parse");
        }

        return (control.Value, rpm.Value);
    }

    internal static FanLevel ParseLevel(string value)
    {
        var normalized = value.Trim().ToLowerInvariant();
        return normalized switch
        {
            "auto" => FanLevel.BiosAuto,
            "disengaged" or "full-speed" => FanLevel.FullSpeed,
            _ when int.TryParse(normalized, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)
                   && n is >= 0 and <= EcRegisters.MaxNormalLevel => FanLevel.FromIndex(n),
            _ => throw new EcTransportException(
                $"Unrecognized thinkpad_acpi fan level '{value}'.",
                EcRegisters.FanControl, "proc-parse"),
        };
    }

    private IReadOnlyList<TemperatureReading> ReadTemperatures()
    {
        var hwmonDir = FindThinkPadHwmonDirectory(_options.HwmonBasePath);
        if (hwmonDir is not null)
        {
            var readings = new List<TemperatureReading>(EcSensors.All.Count);
            var anyValid = false;

            for (var i = 0; i < EcSensors.All.Count; i++)
            {
                var sensor = EcSensors.All[i];
                var inputPath = Path.Combine(hwmonDir, $"temp{i + 1}_input");
                int? celsius = null;

                if (File.Exists(inputPath))
                {
                    try
                    {
                        var rawText = File.ReadAllText(inputPath).Trim();
                        if (int.TryParse(rawText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var milli))
                        {
                            var deg = milli / 1000;
                            if (deg is > 0 and < 128)
                            {
                                celsius = deg;
                                anyValid = true;
                            }
                        }
                    }
                    catch
                    {
                        // Unreadable channel treated as absent.
                    }
                }

                readings.Add(new TemperatureReading(sensor.Register, sensor.Name, celsius));
            }

            if (anyValid)
            {
                return readings;
            }
        }

        return ReadThermalProcFallback();
    }

    private IReadOnlyList<TemperatureReading> ReadThermalProcFallback()
    {
        if (!File.Exists(_options.ThermalProcPath))
        {
            throw new EcTransportException(
                $"No valid thinkpad hwmon sensors under '{_options.HwmonBasePath}' and '{_options.ThermalProcPath}' was not found.",
                EcRegisters.Temp0, "thermal-read");
        }

        string text;
        try
        {
            text = File.ReadAllText(_options.ThermalProcPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new EcTransportException($"Failed to read '{_options.ThermalProcPath}': {ex.Message}",
                EcRegisters.Temp0, "thermal-read", ex);
        }

        const string prefix = "temperatures:";
        var idx = text.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
        if (idx < 0)
        {
            throw new EcTransportException($"Invalid format in '{_options.ThermalProcPath}'.",
                EcRegisters.Temp0, "thermal-parse");
        }

        var tokens = text[(idx + prefix.Length)..]
            .Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

        var readings = new List<TemperatureReading>(EcSensors.All.Count);
        for (var i = 0; i < EcSensors.All.Count; i++)
        {
            var sensor = EcSensors.All[i];
            int? celsius = null;
            if (i < tokens.Length &&
                int.TryParse(tokens[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var deg) &&
                deg is > 0 and < 128)
            {
                celsius = deg;
            }

            readings.Add(new TemperatureReading(sensor.Register, sensor.Name, celsius));
        }

        return readings;
    }

    internal static string? FindThinkPadHwmonDirectory(string hwmonBasePath)
    {
        if (!Directory.Exists(hwmonBasePath))
        {
            return null;
        }

        try
        {
            foreach (var dir in Directory.EnumerateDirectories(hwmonBasePath, "hwmon*").OrderBy(d => d, StringComparer.Ordinal))
            {
                var namePath = Path.Combine(dir, "name");
                if (!File.Exists(namePath)) continue;

                var name = File.ReadAllText(namePath).Trim();
                if (name.Equals("thinkpad", StringComparison.OrdinalIgnoreCase))
                {
                    return dir;
                }
            }
        }
        catch
        {
            // Fall through to null.
        }

        return null;
    }

    private void TryWriteWatchdog(int seconds)
    {
        try
        {
            WriteCommand($"watchdog {seconds}");
        }
        catch
        {
            // Watchdog is a kernel defense-in-depth layer; do not mask primary errors.
        }
    }

    private void WriteCommand(string command)
    {
        if (_options.WriteProcCommand is { } customWriter)
        {
            customWriter(_options.FanProcPath, command);
            return;
        }

        try
        {
            var bytes = Encoding.ASCII.GetBytes(command + "\n");
            using var stream = new FileStream(_options.FanProcPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new EcTransportException($"Failed to write '{command}' to '{_options.FanProcPath}': {ex.Message}",
                EcRegisters.FanControl, "proc-write", ex);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _disposed = true;
    }
}
