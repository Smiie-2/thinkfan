# ThinkFan — spec (v0)

Modern WinUI 3 fan-control app for a ThinkPad E14 Gen 6 (21M7, Core Ultra 5 125H, single fan, EC firmware R2JET48W 1.25).
Reference projects (both Unlicense): Shuzhengz/TPFanCtrl2 (C++, use v2.3.3 EC logic: that version is KNOWN to control this laptop's fan),
scorpion421/TPFanCtrl2---Fan-Control-Plugin (C#, PawnIO). Also mews-se/TPFanCtrl2 v2.7.0 (PawnIO + 0x1600 ThinkPad EC window).

## Hard facts (from probes on the target laptop)
- ACPI fan/thermal IOCTL methods all fail (err 50): ACPI route is closed. Fan must be driven via the Embedded Controller.
- ECDT says EC ports 0x62/0x66. PawnIO is installed + running there; official signed modules LpcACPIEC (ports 0x62/0x66) and
  LpcThinkpadEC (0x1600 window) exist. Windows' WMI thermal-zone temp is stale/useless -> use EC temperature registers.
- Intel DTT (dptftcs) + Lenovo LITSSVC run on the laptop; they may fight fan writes -> watchdog must re-assert levels.
- The build/Hermes host is an MSI desktop, NOT the laptop. Nothing may touch real hardware/EC/drivers from the build host.

## Architecture
- ThinkFan.Core (net10.0 class lib): IEcTransport (ReadByte/WriteByte, with OBF/IBF waits + timeouts), PawnIoEcTransport (real, untested on host),
  FakeEcTransport (tests/simulator), ThinkPadFan model (registers: control 0x2F, fan-select 0x31, RPM 0x84/0x85, temps 0x78-0x7F, 0x80=BIOS auto,
  0x40=disengaged, levels 0-7 — VERIFY against TPFC 2.3.3 source, do not trust these blindly), curve engine (hysteresis, ramp smoothing),
  profiles, safety (105C failsafe -> max fan (default, configurable; stock firmware ramps too slowly, so the app curve does the real work), heartbeat loss/exit/crash -> hand back to BIOS 0x80, watchdog re-assert).
- ThinkFan.Service (Windows service, SYSTEM) owns the EC; ThinkFan.App (WinUI 3, unprivileged) talks to it over a named pipe (JSON lines).
- ThinkFan.App: Draft "A" Fluent Dashboard: left nav (Dashboard, Fan curves, Profiles, Automation, Logs, Settings), Mica backdrop,
  cards for CPU temp / other sensors / Fan RPM+level / active profile, 5-min history graph, quick profiles (Silent/Balanced/Performance/Custom),
  mode switch BIOS|Smart|Manual, safe-state pill showing who controls the fan. Single-fan only (no Fan 2 UI).
- Full feature list targets: curve editor (draggable points), profiles, tray icon+quick switch, start with Windows, CSV logging,
  AC/battery + per-process auto-profile, import of TPFanControl.ini, setup wizard/self-test.

## Phases / safety gates
1. Core + simulator + tests (no hardware).  2. App UI against simulator.  3. Service + IPC.
4. READ-ONLY EC mode on the laptop first (user runs a zip we send). 5. Writes only after reads verified; always BIOS fallback.
