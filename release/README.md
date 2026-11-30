# ThinkFan 0.4.0 — ThinkPad E14 Gen 6

**Windows x64 only.** This release accepts only model `21M7CTO1WW` with BIOS `R2JET48W(1.25 )`. It uses the single fan through the previously demonstrated Type2Classic / `LpcACPIEC` path. It does not install a driver, try Type1, or change security settings. The service and the WinUI 3 dashboard are real; there is no simulator in this package and the app has no offline fallback — if the service is not reachable the dashboard says so and shows no invented readings. The packaged app has a documented way to be driven against a private simulated pipe for verification only (`--fixture-pipe`); that path never ships as a user feature and cannot touch hardware.

## What changed from 0.3.0

- The **WinUI 3 dashboard** replaces the interim WinForms window. Entry point is **`ThinkFan.App.exe`** (the WinForms `ThinkFan.Desktop.exe` is gone). `--check` still reports startup health for the installer.
- Every reading and every write goes through ThinkFan.Service over the ACL-protected named pipe. The dashboard shows a disconnected banner and em-dashes instead of placeholder telemetry when the service is absent.
- The heartbeat runs on its own background loop, independent of window activity, and the client reconnects with backoff without ever re-sending a mode, level or profile — a restarted app never takes the fan over by itself.
- **Fan-curve editing is honest.** The service writes only EC levels 2 and 5, so the only user-editable curve parameter is each profile's **boost threshold** (the temperature at which it steps from level 2 to level 5), validated in the UI and again by the service to **45–75 °C**. The editor keeps its drag-to-move visual; levels are locked to 2/5 and the curve page says so. Automation, Logs and startup/tray toggles are labelled as not implemented rather than faked.
- Display-only demo data is removed: no seeded history, no simulated mainboard/SSD sensors, no 0–7 manual slider. Only the CPU sensor (EC 0x78), the hottest valid EC sensor, fan RPM, the level actually in force, and the service's ownership/mode are shown.

## Install on the laptop

1. Install the machine-wide **Microsoft .NET 10 Desktop Runtime for Windows x64** and the **Windows App Runtime 1.8 (x64)** — the dashboard is a framework-dependent WinUI 3 app:
   - .NET 10: https://dotnet.microsoft.com/download/dotnet/10.0
   - Windows App Runtime 1.8: https://aka.ms/windowsappsdk/1.8/latest/windowsappruntimeinstall-x64.exe
   An SDK is not needed. `Install.ps1` refuses to proceed if either runtime is missing.
2. PawnIO must already be installed and available. Close TPFanControl / TPFanCtrl2 / ThinkPad Fan Control / FanControl completely, including tray apps or services. Do not disable Lenovo/Intel thermal protections.
3. Extract the full ThinkFan ZIP. The installer looks for the existing **x64** `PawnIOLib.dll` in `C:\Program Files\PawnIO`, and for `LpcACPIEC.bin` there or in its `modules` subfolder. It requires the official signed module from [PawnIO.Modules 0.2.12](https://github.com/namazso/PawnIO.Modules/releases/tag/0.2.12), SHA-256 `c38fd116e7aff4d1fdb0a494e296be0a6708e5a22fc72f14587442fb7f8f7906`. If needed, put just that module and your **trusted, previously tested** x64 DLL together in a folder you control and specify `-PawnIoSource` below. The DLL runs as SYSTEM after staging, so never supply an unknown copy. Neither file nor the driver is redistributed in this ZIP.
4. Open **64-bit Windows PowerShell as administrator**, change to the extracted directory, and run:

   ```powershell
   powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Install.ps1
   # Only if the two trusted PawnIO files are stored elsewhere:
   powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Install.ps1 -PawnIoSource 'C:\Path\To\TrustedPawnIOFiles'
   ```

   The script installs into `Program Files\ThinkFan`, registers **manual start**, starts it once, and verifies IPC through `ThinkFan.App.exe --check` (exit 0 means a valid thermal sample with BIOS ownership `0x80`). If the UAC prompt uses a different admin account, pass `-ClientAccount 'COMPUTER\YourUser'`. Optional `-ReadOnly` disables every EC register write, including BIOS hand-back and selector writes; reads still need the ACPI read-command/address port transactions. A missing or mismatched model, module, runtime, or protected install configuration has no override.
5. Open `C:\Program Files\ThinkFan\ThinkFan.App.exe` **without elevation**. After reboot, use `Start-Service ThinkFan` in an elevated PowerShell before opening the app. There is no autostart or saved takeover.

## Use

- **BIOS** gives the fan to firmware. It is the starting mode. **Smart** boosts from level 2 to level 5 when the hottest EC sensor crosses the selected profile's threshold (Silent/Balanced/Performance default 64/56/48 °C), dropping back 4 °C to reduce fan speed. **Manual** requests level 2 or level 5; manual level 2 still boosts at 65 °C. Only the demonstrated values 2 and 5 and the BIOS return value `0x80` can be written.
- Fresh, valid thermal/RPM readings and uncontested fan ownership are required before taking control. The service gives up at 85 °C, on telemetry faults or sustained low RPM, and on unexpected ownership changes rather than reasserting against another writer. If a known competing tool is detected while active, it stops controlling the fan.
- First use: confirm **BIOS / bios / 0x80** and live temperatures, then try Manual 2 and 5 with the laptop idle, observing the RPM after spin-up. Verify BIOS / `0x80` again before using Smart for the first time. Do not stress-test until this passes. Use BIOS before sleep/hibernation. Treat `external`, `unknown`, or `unconfirmed` ownership as a warning, not a successful hand-back.
- On lost heartbeat, client disconnect, controlled stop, or fault, the service stops takeover and attempts verified BIOS hand-back if it owned the fan. A hard kill, driver hang, crash, power transition, or EC failure can prevent that. If BIOS is not confirmed, stop demanding workloads and perform a normal shutdown/restart; check BIOS state before using control again.

## Remove or troubleshoot

Select BIOS, confirm `0x80`, and close the app. Then run `powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Uninstall.ps1` elevated from the extracted folder. It waits for a graceful stop, verifies service deletion, and leaves PawnIO, the Windows App Runtime and .NET alone. Startup failures or recovery warnings appear in **Event Viewer → Windows Logs → Application**. Do not run another fan utility concurrently to troubleshoot.

## Build verification (this package)

Built and tested on the build host with an **isolated private named pipe and a simulated Type2 EC**: no driver, service registration, elevation or real EC access occurred. `ThinkFan.App.exe` was launched from the published output in an interactive desktop session against a private fixture pipe, rendering live simulated telemetry (CPU/hottest °C, RPM, BIOS ownership) with no error banner. The installed service, strict EC reads, GUI telemetry, threshold edits and BIOS response/hand-back still need acceptance on the actual laptop.
