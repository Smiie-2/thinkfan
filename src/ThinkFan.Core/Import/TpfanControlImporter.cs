using System.Globalization;
using ThinkFan.Core.Curves;
using ThinkFan.Core.Ec;
using ThinkFan.Core.Profiles;

namespace ThinkFan.Core.Import;

/// <summary>One parsed TPFanControl.ini file, reduced to what this app can honour.</summary>
public sealed class TpfanControlConfig
{
    /// <summary>
    /// <c>Active=</c> as TPFC defines it (TPFanControl.ini:35-43): 0 = read-only, 1 = allow control,
    /// 2 = start in Smart, 3 = start in Manual.
    /// </summary>
    public int Active { get; set; }

    /// <summary><c>ManFanSpeed=</c>: level used in Manual mode (TPFanControl.ini:44-47).</summary>
    public int ManFanSpeed { get; set; } = 7;

    /// <summary><c>ManModeExit=</c>: temperature at which Manual reverts to Smart (ini:48-55, default 80).</summary>
    public int ManModeExit { get; set; } = 80;

    /// <summary><c>Cycle=</c>: seconds between sensor checks (ini:82-84, default 5).</summary>
    public int Cycle { get; set; } = 5;

    /// <summary><c>MaxReadErrors=</c>: consecutive EC read errors before falling back to BIOS (ini:133-139, default 10).</summary>
    public int MaxReadErrors { get; set; } = 10;

    /// <summary><c>Lev64Norm=</c>: whether level 64 behaves as a normal level (ini:292-300).</summary>
    public bool Lev64Norm { get; set; } = true;

    /// <summary><c>NoExtSensor=</c>: skip the 0xC0..0xC3 sensors (ini:86-92).</summary>
    public bool NoExtSensor { get; set; }

    /// <summary><c>IgnoreSensors=</c>: comma separated 3-letter names excluded from the max (ini:157-164).</summary>
    public List<string> IgnoreSensors { get; } = new();

    /// <summary><c>SensorName1..12=</c> overrides (ini:165-183).</summary>
    public Dictionary<int, string> SensorNames { get; } = new();

    /// <summary><c>IconLevels=</c>: yellow/orange/red boundaries (ini:117-124).</summary>
    public int[] IconLevels { get; } = { 65, 75, 80 };

    /// <summary>Primary curve, from <c>Level=</c> lines (ini:265-275).</summary>
    public List<(int Temp, int Fan, int HystUp, int HystDown)> Levels { get; } = new();

    /// <summary>Secondary curve, from <c>Level2=</c> lines (ini:276-286).</summary>
    public List<(int Temp, int Fan, int HystUp, int HystDown)> Levels2 { get; } = new();

    /// <summary><c>MenuLabelSM1=</c> / <c>MenuLabelSM2=</c> labels, trailing '/' stripped.</summary>
    public string? MenuLabelSM1 { get; set; }

    /// <summary>Second profile label.</summary>
    public string? MenuLabelSM2 { get; set; }

    /// <summary>Lines that looked like a setting but were not recognised.</summary>
    public List<string> UnknownKeys { get; } = new();

    /// <summary>True when at least one usable <c>Level=</c> line was found.</summary>
    public bool HasCurve => Levels.Count > 0;

    /// <summary>
    /// TPFC's Fahrenheit detection: if the first level's temperature is 80 or above the whole file
    /// is interpreted as Fahrenheit (TPFanControl.ini:14, misc.cpp:536
    /// <c>if (this-&gt;SmartLevels[0].temp &gt;= 80) Fahrenheit = true;</c>).
    /// </summary>
    public bool IsFahrenheit => Levels.Count > 0 && Levels[0].Temp >= 80;

    /// <summary>
    /// Builds a <see cref="FanProfile"/> from the primary curve. Fahrenheit input is converted so
    /// the resulting profile is always Celsius.
    /// </summary>
    public FanProfile ToProfile(string id = "imported-tpfancontrol", string? displayName = null)
    {
        if (!HasCurve) throw new CurveValidationException("The file contains no Level= lines.");

        var levels = Levels.Select(l => IsFahrenheit
            ? ((int)Math.Round((l.Temp - 32) * 5.0 / 9.0), l.Fan, l.HystUp, (int)Math.Round(l.HystDown * 5.0 / 9.0))
            : l);

        var name = displayName ?? MenuLabelSM1 ?? "Imported TPFanControl";

        var profile = ProfileLibrary.FromIniLevels(id, name, levels);

        return profile with
        {
            Floor = FanLevel.Off,
            Ceiling = FanLevel.Level7,
        };
    }
}

/// <summary>
/// Reads TPFanControl.ini files (TPFanCtrl2 2.3.3 format, see archive copies in that repo's
/// <c>fancontrol/TPFanControl.ini</c>).
/// </summary>
/// <remarks>
/// Parser rules copied from TPFC's own <c>ReadConfig</c> (fancontrol/misc.cpp:27-695):
/// <list type="bullet">
/// <item>case-insensitive <c>key=value</c>, one per line, no sections;</item>
/// <item>everything after <c>//</c> is a comment, including a trailing comment on a level line —
/// that is how TPFanControl.ini ships two alternative curves on one line
/// (<c>Level=50 0 0 0 // Level2=70 0 0 0</c>, ini:271);</item>
/// <item><c>Level=</c> expects <c>temp fan hystUp hystDown</c>, with missing fields defaulting to 0;</item>
/// <item>leading '//' comments out a setting, so commented lines are skipped entirely.</item>
/// </list>
/// </remarks>
public static class TpfanControlImporter
{
    /// <summary>Parses ini text.</summary>
    public static TpfanControlConfig Parse(string iniText)
    {
        ArgumentNullException.ThrowIfNull(iniText);

        var config = new TpfanControlConfig();

        foreach (var rawLine in iniText.Split('\n'))
        {
            var line = StripComment(rawLine).Trim();
            if (line.Length == 0) continue;
            if (IsCommentedOut(rawLine)) continue;

            var separator = line.IndexOf('=');
            if (separator <= 0) continue;

            var key = line[..separator].Trim();
            var value = line[(separator + 1)..].Trim();

            ApplyKey(config, key, value);
        }

        return config;
    }

    /// <summary>Reads and parses a file.</summary>
    public static TpfanControlConfig ParseFile(string path) => Parse(File.ReadAllText(path));

    private static void ApplyKey(TpfanControlConfig config, string key, string value)
    {
        var lower = key.ToLowerInvariant();

        // Level= and Level2= first: they are the only keys where an sscanf-style tail matters.
        if (lower == "level")
        {
            config.Levels.Add(ParseLevel(value));
            return;
        }

        if (lower == "level2")
        {
            config.Levels2.Add(ParseLevel(value));
            return;
        }

        if (lower == "sensoroffset" || lower.StartsWith("sensoroffset", StringComparison.Ordinal))
        {
            // Not modelled: this app reports raw EC temperatures. Ignored silently.
            return;
        }

        if (lower.StartsWith("sensorname", StringComparison.Ordinal))
        {
            var suffix = lower["sensorname".Length..];
            if (int.TryParse(suffix, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index) && index is >= 1 and <= 16)
            {
                var name = value.Trim();
                if (name.Length > 3) name = name[..3];
                config.SensorNames[index] = name;
            }
            return;
        }

        if (lower.StartsWith("menulabel", StringComparison.Ordinal))
        {
            // TPFC copies until the first '/' and drops everything after it
            // (fancontrol/misc.cpp:106-112: "copy until '/' excluding tab, carr ret, new line").
            var label = value;
            var slash = label.IndexOf('/');
            if (slash >= 0) label = label[..slash];
            label = label.Trim();

            if (lower.EndsWith("sm2", StringComparison.Ordinal)) config.MenuLabelSM2 = label;
            else config.MenuLabelSM1 = label;
            return;
        }

        switch (lower)
        {
            case "active":
                config.Active = ParseInt(value, config.Active);
                return;
            case "manfanspeed":
                config.ManFanSpeed = ParseInt(value, config.ManFanSpeed);
                return;
            case "manmodeexit":
                config.ManModeExit = ParseInt(value, config.ManModeExit);
                return;
            case "cycle":
                config.Cycle = ParseInt(value, config.Cycle);
                return;
            case "maxreaderrors":
                config.MaxReadErrors = ParseInt(value, config.MaxReadErrors);
                return;
            case "lev64norm":
                config.Lev64Norm = ParseInt(value, 1) != 0;
                return;
            case "noextsensor":
                config.NoExtSensor = ParseInt(value, 0) != 0;
                return;
            case "ignoresensors":
                config.IgnoreSensors.Clear();
                foreach (var part in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    config.IgnoreSensors.Add(part.ToLowerInvariant());
                return;
            case "iconlevels":
            {
                var numbers = ParseInts(value);
                for (var i = 0; i < Math.Min(3, numbers.Count); i++) config.IconLevels[i] = numbers[i];
                return;
            }
            case "fanbeep":
            case "bluetoothedr":
            case "processpriority":
            case "noballons":
            case "startminimized":
            case "stayontop":
            case "slimdialog":
            case "showtempicon":
            case "iconcycle":
            case "reiccycle":
            case "showbiasedtemps":
            case "showall":
            case "log2file":
            case "log2csv":
            case "iconcolorfan":
            case "minimizetotray":
            case "minimizeonclose":
            case "hotkeys":
            case "secwinuptime":
            case "secstartdelay":
            case "nowaitmessage":
            case "runs_as_service":
            case "portbackend":
                // Understood but not applicable to this app (UI/legacy options).
                return;
            default:
                config.UnknownKeys.Add(key);
                return;
        }
    }

    private static (int Temp, int Fan, int HystUp, int HystDown) ParseLevel(string value)
    {
        var numbers = ParseInts(value);
        return (
            numbers.Count > 0 ? numbers[0] : 0,
            numbers.Count > 1 ? numbers[1] : 0,
            numbers.Count > 2 ? numbers[2] : 0,
            numbers.Count > 3 ? numbers[3] : 0);
    }

    private static List<int> ParseInts(string value)
    {
        var numbers = new List<int>();
        foreach (var token in value.Split(new[] { ' ', '\t', ',' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
                numbers.Add(number);
            else
                break;  // sscanf stops at the first non-numeric token
        }
        return numbers;
    }

    private static int ParseInt(string value, int fallback) =>
        int.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : fallback;

    /// <summary>
    /// A line is commented out when its first non-space characters are '//' — TPFC's convention for
    /// shipping disabled settings (TPFanControl.ini:172-183).
    /// </summary>
    private static bool IsCommentedOut(string rawLine)
    {
        var trimmed = rawLine.TrimStart();
        return trimmed.StartsWith("//", StringComparison.Ordinal) || trimmed.StartsWith(';');
    }

    /// <summary>Removes a trailing <c>//</c> comment.</summary>
    private static string StripComment(string line)
    {
        var index = line.IndexOf("//", StringComparison.Ordinal);
        return index >= 0 ? line[..index] : line;
    }
}
