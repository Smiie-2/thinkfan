using System.Text;

namespace ThinkFan.Probe;

/// <summary>Builds a concise, GitHub-Issue-ready Markdown summary with zero PII.</summary>
public static class MarkdownSummaryBuilder
{
    public static string Build(DiagnosticReport report)
    {
        var sb = new StringBuilder();
        var model = report.Machine.Model ?? "Unknown";
        var family = report.Machine.SystemFamily ?? "ThinkPad";

        sb.AppendLine($"# ThinkPad Hardware Probe Report — {model} ({family})");
        sb.AppendLine();
        sb.AppendLine($"- **Tool:** `ThinkFan.Probe` v{report.ToolVersion} (schema v{report.SchemaVersion})");
        sb.AppendLine($"- **Mode:** `{report.Mode}`");
        sb.AppendLine($"- **Generated (UTC):** {report.GeneratedUtc:yyyy-MM-dd HH:mm:ss}Z");
        sb.AppendLine();

        sb.AppendLine("## Machine & Environment");
        sb.AppendLine("| Field | Value |");
        sb.AppendLine("| --- | --- |");
        sb.AppendLine($"| Manufacturer / Family | {report.Machine.Manufacturer ?? "—"} / {report.Machine.SystemFamily ?? "—"} |");
        sb.AppendLine($"| Model (MTM) / Prefix | `{model}` / `{report.Machine.ModelPrefix ?? "—"}` |");
        sb.AppendLine($"| BaseBoard / SKU | `{report.Machine.BaseBoardProduct ?? "—"}` / `{report.Machine.SystemSkuNumber ?? "—"}` |");
        sb.AppendLine($"| BIOS / EC Version | `{report.Machine.BiosVersion ?? "—"}` / `{FormatEcVersion(report.Machine)}` |");
        sb.AppendLine($"| CPU | {report.Machine.CpuName ?? "—"} |");
        sb.AppendLine($"| OS / Arch / Elevated | {report.Machine.OsVersion} ({report.Machine.OsArchitecture}) / {report.Machine.IsElevated} |");
        sb.AppendLine($"| PawnIO Service / Lib | `{report.Machine.PawnIoServiceState}` / `{report.Machine.PawnIoLibVersion ?? "not loaded"}` |");
        sb.AppendLine($"| Competing Fan Tools | {(report.Environment.CompetingFanTools.Count > 0 ? string.Join(", ", report.Environment.CompetingFanTools) : "None")} |");
        sb.AppendLine();

        if (report.Environment.ThermalServices.Count > 0)
        {
            sb.AppendLine("### Thermal & Driver Services");
            sb.AppendLine("| Service | State | Start Mode |");
            sb.AppendLine("| --- | --- | --- |");
            foreach (var svc in report.Environment.ThermalServices)
                sb.AppendLine($"| `{svc.Name}` | `{svc.State}` | `{svc.StartMode ?? "—"}` |");
            sb.AppendLine();
        }

        sb.AppendLine("## EC Transport Probes");
        if (report.TransportProbes.Count == 0)
        {
            sb.AppendLine("_No EC transport probes were run (e.g., WMI-only mode)._");
        }
        else
        {
            sb.AppendLine("| Layout | Module | Found | SHA-256 Match | Result | Initial `0x2F` | Error |");
            sb.AppendLine("| --- | --- | --- | --- | --- | --- | --- |");
            foreach (var tp in report.TransportProbes)
            {
                var sha = tp.ModuleSha256Matched.HasValue ? (tp.ModuleSha256Matched.Value ? "Yes" : "NO") : "—";
                var res = tp.Succeeded ? "OK" : "Failed";
                sb.AppendLine($"| `{tp.LayoutName}` | `{tp.ModuleName}` | {tp.ModuleFound} | {sha} | {res} | `{tp.InitialFanControlHex ?? "—"}` | {EscapeCell(tp.Error)} |");
            }
        }
        sb.AppendLine();

        if (report.Probe is not null)
        {
            var p = report.Probe;
            sb.AppendLine("## Read-Only EC Telemetry");
            sb.AppendLine($"- **Selected Transport:** `{p.TransportWorked ?? "None"}`");
            sb.AppendLine($"- **Samples:** {p.Samples.Count} (read errors: {p.Timing.ErrorCount}, latency min/median/max: {p.Timing.MinMs:0.##} / {p.Timing.MedianMs:0.##} / {p.Timing.MaxMs:0.##} ms)");
            sb.AppendLine($"- **Observed `0x2F`:** {string.Join(", ", p.Control.ObservedControlsHex.DefaultIfEmpty("—"))} (always `0x80`: {p.Control.AlwaysBiosAuto})");
            sb.AppendLine($"- **Observed `0x31`:** {string.Join(", ", p.Control.ObservedFanSelectHex.DefaultIfEmpty("—"))}");
            sb.AppendLine($"- **Fan RPM Range:** {(p.Control.RpmMin.HasValue ? $"{p.Control.RpmMin}–{p.Control.RpmMax} RPM" : "—")} (implausible reads: {p.Control.ImplausibleRpmCount})");
            sb.AppendLine();

            var activeSensors = p.SensorSummaries.Where(s => s.ValidSamples > 0).ToList();
            var absentCount = p.SensorSummaries.Count - activeSensors.Count;
            sb.AppendLine($"### Active Temperature Sensors ({activeSensors.Count} active, {absentCount} absent/0x80)");
            if (activeSensors.Count > 0)
            {
                sb.AppendLine("| Register | Name | Valid / Total | Min–Max °C | Distinct |");
                sb.AppendLine("| --- | --- | --- | --- | --- |");
                foreach (var s in activeSensors)
                    sb.AppendLine($"| `{s.RegisterHex}` | `{s.Name}` | {s.ValidSamples}/{s.ValidSamples + s.AbsentSamples} | {s.MinCelsius}–{s.MaxCelsius} °C | {s.DistinctValueCount} |");
            }
            sb.AppendLine();
        }

        if (report.WriteVerification is not null)
        {
            var w = report.WriteVerification;
            sb.AppendLine("## Guarded Write Verification");
            sb.AppendLine($"- **Baseline:** `0x2F={w.BaselineControlHex ?? "—"}`, `{w.BaselineRpm?.ToString() ?? "—"} RPM`");
            sb.AppendLine($"- **RPM Responded:** {w.RpmResponded} | **BIOS Hand-back Verified (`0x80`):** {w.BiosHandbackVerified}");
            if (!string.IsNullOrEmpty(w.AbortedReason))
                sb.AppendLine($"- **Aborted:** {w.AbortedReason}");
            sb.AppendLine();

            if (w.Steps.Count > 0)
            {
                sb.AppendLine("| Step | Target `0x2F` | Read-back | RPM (min–max / final) | Max °C | Overwritten? | Error |");
                sb.AppendLine("| --- | --- | --- | --- | --- | --- | --- |");
                foreach (var st in w.Steps)
                {
                    var rpmRange = st.MinRpm.HasValue ? $"{st.MinRpm}–{st.MaxRpm} / {st.FinalRpm}" : $"{st.FinalRpm?.ToString() ?? "—"}";
                    sb.AppendLine($"| {st.TargetLabel} | `0x{st.TargetControlByte:X2}` | `{st.ReadBackHex ?? "—"}` | {rpmRange} | {st.MaxTempC?.ToString() ?? "—"} | {st.ExternalOverwriteDetected} | {EscapeCell(st.Error)} |");
                }
                sb.AppendLine();
            }

            if (w.DualFanCheck is not null)
            {
                var d = w.DualFanCheck;
                sb.AppendLine($"- **Dual-Fan `0x31` Check:** initial `0x31={d.InitialFanSelectHex ?? "—"}`, Fan1 `{d.Fan1Rpm?.ToString() ?? "—"} RPM`, Fan2 `{d.Fan2Rpm?.ToString() ?? "—"} RPM`, `DualFanLikely={d.DualFanLikely}`{(d.Error is null ? "" : $" ({d.Error})")}");
                sb.AppendLine();
            }
        }

        sb.AppendLine("---");
        sb.AppendLine("_Privacy note: this report excludes serial numbers, SMBIOS UUIDs, computer hostnames, Windows usernames, and user-profile file paths._");
        return sb.ToString();
    }

    private static string FormatEcVersion(MachineMetadata m) =>
        m.EcMajorVersion.HasValue && m.EcMinorVersion.HasValue
            ? $"{m.EcMajorVersion}.{m.EcMinorVersion}"
            : "—";

    private static string EscapeCell(string? text) =>
        string.IsNullOrWhiteSpace(text) ? "—" : text.Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");
}
