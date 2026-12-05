using System.Text.RegularExpressions;

namespace ThinkFan.Service;

public sealed record SupportedTarget(string Model, string NormalizedBios, string DisplayName);

public static partial class TargetIdentity
{
    public static IReadOnlyList<SupportedTarget> SupportedTargets { get; } =
    [
        new("21M7CTO1WW", "R2JET48W(1.25)", "ThinkPad E14 Gen 6"),
    ];

    public static void RequireMatch(string? model, string? bios)
    {
        var normModel = model?.Trim() ?? string.Empty;
        var normBios = NormalizeBios(bios);

        foreach (var target in SupportedTargets)
        {
            if (string.Equals(normModel, target.Model, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(normBios, target.NormalizedBios, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }

        throw new InvalidOperationException(
            $"Unsupported machine/BIOS: '{model}' / '{bios}'. Expected 21M7CTO1WW / R2JET48W (1.25).");
    }

    public static string NormalizeBios(string? bios)
    {
        if (string.IsNullOrWhiteSpace(bios))
        {
            return string.Empty;
        }

        var trimmed = bios.Trim();
        trimmed = OpenParenRegex().Replace(trimmed, "(");
        trimmed = CloseParenRegex().Replace(trimmed, ")");
        return trimmed;
    }

    public static bool IsFanTool(string name) =>
        OperatingSystem.IsLinux() ? IsLinuxFanTool(name) : IsWindowsFanTool(name);

    public static bool IsWindowsFanTool(string name) =>
        name.StartsWith("tpfanctrl", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("tpfancontrol", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("thinkpadfancontrol", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("FanControl", StringComparison.OrdinalIgnoreCase);

    public static bool IsLinuxFanTool(string name) =>
        name.Equals("thinkfan", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("zcfan", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("nbfc_service", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("nbfc", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("fancontrol", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("tpfand", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("thinkfan-ui", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"\s*\(\s*")]
    private static partial Regex OpenParenRegex();

    [GeneratedRegex(@"\s*\)")]
    private static partial Regex CloseParenRegex();
}
