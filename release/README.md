# ThinkFan 0.4.0 — ThinkPad E14 Gen 6

**Windows x64 only.** This release accepts only model `21M7CTO1WW` with BIOS `R2JET48W(1.25 )`. It uses the single fan through the previously demonstrated Type2Classic / `LpcACPIEC` path. It does not install a driver, try Type1, or change security settings. The service and the WinUI 3 dashboard are real; there is no simulator in this package and the app has no offline fallback — if the service is not reachable the dashboard says so and shows no invented readings. The packaged app has a documented way to be driven against a private simulated pipe for verification only (`--fixture-pipe`); that path never ships as a user feature and cannot touch hardware.

## What changed from 0.3.0

- The **WinUI 3 dashboard** replaces the interim WinForms window. Entry point is **`ThinkFan.App.exe`** (the WinForms `ThinkFan.Desktop.exe` is gone). `--check` still reports startup health for the installer.
- Every reading and every write goes through ThinkFan.Service over the ACL-protected named pipe. The dashboard shows a disconnected banner and em-dashes instead of placeholder telemetry when the service is absent.
- The heartbeat runs on its own background loop, independent of window activity, and the client reconnects with backoff without ever re-sending a mode, level or profile — a restarted app never takes the fan over by itself.
- **Full EC fan levels (0–7 and Disengaged `0x40`) + multi-point `%` fan curves:** Manual mode lets you pick any EC level (`0` off, `1–7`, or `0x40` Disengaged). Smart mode lets you author a FanControl-style multi-point `%` curve (`20–120 °C`, `0–100 %`, `0–10 °C` hysteresis) per profile (`Silent`, `Balanced`, `Performance`); the service validates the curve and translates it cleanly across levels `0–7` and `0x40` (`100 %`), while keeping `0x80` reserved for BIOS hand-back. Automation, Logs and startup/tray toggles remain labelled as not implemented.
- Display-only demo data is removed: no seeded history, no simulated mainboard/SSD sensors. Only the CPU sensor (EC 0x78), the hottest valid EC sensor, fan RPM, the level actually in force, and the service's ownership/mode are shown.

## Install on the laptop

Run **`ThinkFan-E14Gen6-0.4.0-Setup.exe`** on the ThinkPad E14 Gen 6 (`21M7CTO1WW`, BIOS `R2JET48W(1.25 )`).

The installer is **all-in-one and self-contained** — no separate .NET runtime, Windows App Runtime, or PawnIO download is required:

- Self-contained **`ThinkFan.App.exe`** (WinUI 3 + Windows App Runtime 1.8 + .NET 10 runtime)
- Self-contained **`ThinkFan.Service.exe`** (runs as LocalSystem)
- Official signed **`LpcACPIEC.bin`** (`0.2.12`, pinned SHA-256 `c38fd116e7aff4d1fdb0a494e296be0a6708e5a22fc72f14587442fb7f8f7906`)
- Official signed **`PawnIO_setup.exe`** (`2.2.0.0`, installed silently if the PawnIO driver or `PawnIOLib.dll` is not already present; stages `PawnIOLib.dll` into `C:\Program Files\ThinkFan`)

Before running `ThinkFan-E14Gen6-0.4.0-Setup.exe`:
- Close TPFanControl / TPFanCtrl2 / ThinkPad Fan Control / FanControl completely, including tray apps or services. Do not disable Lenovo/Intel thermal protections.
- Keep **Optional Read-only monitoring mode** unchecked for fan control, or check it during install to disable all EC fan writes (`control.mode = readonly`).

What the installer does automatically:
1. Checks machine model (`21M7CTO1WW`) and BIOS (`R2JET48W(1.25 )`) and aborts on other machines or if a conflicting fan utility is running.
2. Installs the bundled signed PawnIO driver silently if not already present (prompting for reboot only if PawnIO returns exit code `3010`).
3. Installs into `C:\Program Files\ThinkFan`, stages `PawnIOLib.dll`, verifies `LpcACPIEC.bin`, locks the directory ACL to `SYSTEM`, `Administrators`, and read/execute `Users`, and binds the named pipe (`client.sid`) to your interactive Windows user account.
4. Registers and starts the **`ThinkFan`** Windows service (`start= auto`), verifies IPC health and BIOS ownership (`0x80`) via `ThinkFan.App.exe --check` as your desktop user, and adds a **ThinkFan** shortcut to Start Menu (and optionally Desktop).

Open **ThinkFan** from the Start Menu **without elevation**. Even when the service is running, ThinkFan starts in **BIOS** (`0x80`) with no automatic takeover until you select **Manual** or **Smart**.

## Use

- **BIOS** gives the fan to firmware (`0x80`). It is the starting mode. **Smart** evaluates the selected profile's multi-point `%` curve against the hottest valid EC sensor and translates it to EC levels `0–7` or Disengaged (`0x40`) with downward hysteresis. **Manual** holds any selected level (`0–7` or `0x40`).
- **Caution on levels `0` and `0x40`:** Level `0` stops the fan completely, and `0x40` (Disengaged) runs at maximum unregulated speed; test them under observation first. Only `0–7`, `0x40`, and the BIOS return value `0x80` can be written to `0x2F`.
- Fresh, valid thermal/RPM readings and uncontested fan ownership are required before taking control. The service gives up at 100 °C as an emergency security fallback (so the quieter firmware curve does not take over while you are running high fan speeds under heavy load), on telemetry faults or sustained low RPM (when level > 0), and on unexpected ownership changes rather than reasserting against another writer. If a known competing tool is detected while active, it stops controlling the fan.
- First use: confirm **BIOS / bios / 0x80** and live temperatures, then test Manual levels (starting with `2` and `5`, then `1–7` / `0` / `0x40` with the laptop idle) while observing RPM. Verify BIOS / `0x80` again before using Smart. Do not stress-test until this passes. Use BIOS before sleep/hibernation. Treat `external`, `unknown`, or `unconfirmed` ownership as a warning, not a successful hand-back.
- On lost heartbeat, client disconnect, controlled stop, or fault, the service stops takeover and attempts verified BIOS hand-back if it owned the fan. A hard kill, driver hang, crash, power transition, or EC failure can prevent that. If BIOS is not confirmed, stop demanding workloads and perform a normal shutdown/restart; check BIOS state before using control again.

## Remove or troubleshoot

Select BIOS, confirm `0x80`, and close the app. Uninstall **ThinkFan** cleanly from **Windows Settings → Apps → Installed apps** (the uninstaller stops and deletes the `ThinkFan` service, removes `C:\Program Files\ThinkFan` and its shortcuts, and leaves the shared PawnIO driver alone). Startup failures or recovery warnings appear in **Event Viewer → Windows Logs → Application**. Do not run another fan utility concurrently to troubleshoot.

## Build verification (this package)

Built and tested on the build host with an **isolated private named pipe and a simulated Type2 EC**: no driver, service registration, elevation or real EC access occurred. The self-contained `ThinkFan.App.exe` was launched in an interactive desktop session against a private fixture pipe, rendering live simulated telemetry (CPU/hottest °C, RPM, BIOS ownership) and verified end-to-end across Manual levels (`0`, `3`, `0x40`), Smart curve saves/translation, BIOS hand-back, disconnect, and reconnect. The installed service, strict EC reads, and real BIOS/EC fan response still need acceptance on the actual laptop.
