namespace ThinkFan.Service;

/// <summary>
/// Reads PII-free model and BIOS identity from Linux sysfs DMI (<c>/sys/class/dmi/id</c>).
/// </summary>
public static class LinuxDmiReader
{
    public const string DefaultDmiRoot = "/sys/class/dmi/id";

    public static (string? Model, string? Bios) Read(string dmiRoot = DefaultDmiRoot)
    {
        var model = ReadTrimmed(Path.Combine(dmiRoot, "product_name"));
        var bios = ReadTrimmed(Path.Combine(dmiRoot, "bios_version"));
        return (model, bios);
    }

    internal static string? ReadTrimmed(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            var value = File.ReadAllText(path).Trim();
            return string.IsNullOrEmpty(value) ? null : value;
        }
        catch
        {
            return null;
        }
    }
}
