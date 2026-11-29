namespace ThinkFan.Service;

public static class TargetIdentity
{
    public static void RequireMatch(string? model, string? bios)
    {
        if (!string.Equals(model?.Trim(), "21M7CTO1WW", StringComparison.OrdinalIgnoreCase) ||
            !(string.Equals(bios?.Trim(), "R2JET48W(1.25 )", StringComparison.OrdinalIgnoreCase) ||
              string.Equals(bios?.Trim(), "R2JET48W(1.25)", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"Unsupported machine/BIOS: '{model}' / '{bios}'. Expected 21M7CTO1WW / R2JET48W (1.25).");
    }

    public static bool IsFanTool(string name) => name.StartsWith("tpfanctrl", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("tpfancontrol", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("thinkpadfancontrol", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("FanControl", StringComparison.OrdinalIgnoreCase);
}
