# ThinkFan 0.3.0 — ThinkPad E14 Gen 6

**Windows x64 only.** This release accepts only model `21M7CTO1WW` with BIOS `R2JET48W(1.25 )`. It uses the single fan through the previously demonstrated Type2Classic / `LpcACPIEC` path. It does not install a driver, try Type1, or change security settings. The Windows service and desktop client are real; the simulator is not packaged.

## Install on the laptop

1. Install the machine-wide [Microsoft .NET 10 Desktop Runtime for Windows x64](https://dotnet.microsoft.com/download/dotnet/10.0). An SDK is not needed. PawnIO must already be installed and available. Close TPFanControl / TPFanCtrl2 / ThinkPad Fan Control / FanControl completely, including tray apps or services. Do not disable Lenovo/Intel thermal protections.
2. Extract the full ThinkFan ZIP. The installer looks for the existing **x64** `PawnIOLib.dll` in `C:\Program Files\PawnIO`, and for `LpcACPIEC.bin` there or in its `modules` subfolder. It requires the official signed module from [PawnIO.Modules 0.2.12](https://github.com/namazso/PawnIO.Modules/releases/tag/0.2.12), SHA-256 `c38fd116e7aff4d1fdb0a494e296be0a6708e5a22fc72f14587442fb7f8f7906`. If needed, put just that module and your **trusted, previously tested** x64 DLL together in a folder you control and specify `-PawnIoSource` below. The DLL runs as SYSTEM after staging, so never supply an unknown copy. Neither file nor the driver is redistributed in this ZIP.
3. Open **64-bit Windows PowerShell as administrator**, change to the extracted directory, and run:

   ```powershell
   powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Install.ps1
   # Only if the two trusted PawnIO files are stored elsewhere:
   powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Install.ps1 -PawnIoSource 'C:\Path\To\TrustedPawnIOFiles'
   ```

   The script installs into `Program Files\ThinkFan`, registers **manual start**, starts it once, and verifies that IPC reports a valid thermal sample and BIOS ownership (`0x80`). If the UAC prompt uses a different admin account, pass `-ClientAccount 'COMPUTER\YourUser'`. Optional `-ReadOnly` disables every EC register write, including BIOS hand-back and selector writes; reads still need the ACPI read-command/address port transactions. A missing or mismatched model, module, or protected install configuration has no override.
4. Open `C:\Program Files\ThinkFan\ThinkFan.Desktop.exe` **without elevation**. After reboot, use `Start-Service ThinkFan` in an elevated PowerShell before opening the app. There is no autostart or saved takeover.

## Use

- **BIOS** gives the fan to firmware. It is the starting mode. **Smart** uses Silent, Balanced, or Performance. These boost from 2 to 5 at 64, 56, or 48 °C respectively (4 °C drop to reduce fan speed). **Manual** requests 2 or 5; manual 2 still boosts at 65 °C. Only the demonstrated values 2 and 5 and the BIOS return value `0x80` can be written.
- Fresh, valid thermal/RPM readings and uncontested fan ownership are required before taking control. The service gives up at 85 °C, on telemetry faults or sustained low RPM, and on unexpected ownership changes rather than reasserting against another writer. If a known competing tool is detected while active, it stops controlling the fan. If it still sees its own last value it attempts BIOS hand-back, not repeated competing level writes.
- First use: confirm **BIOS / bios / 0x80** and live temperatures, then try Manual 2 and 5 with the laptop idle, observing the RPM after spin-up. Verify BIOS / `0x80` again before using Smart for the first time. Do not stress-test until this passes. Use BIOS before sleep/hibernation. Treat `external`, `unknown`, or `unconfirmed` ownership as a warning, not a successful hand-back.
- On lost heartbeat, client disconnect, controlled stop, or fault, the service stops takeover and attempts verified BIOS hand-back if it owned the fan. A hard kill, driver hang, crash, power transition, or EC failure can prevent that. If BIOS is not confirmed, stop demanding workloads and perform a normal shutdown/restart; check BIOS state before using control again.

## Remove or troubleshoot

Select BIOS, confirm `0x80`, and close the app. Then run `powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Uninstall.ps1` elevated from the extracted folder. It waits for a graceful stop, verifies service deletion, and leaves PawnIO and .NET alone. Startup failures or recovery warnings appear in **Event Viewer → Windows Logs → Application**. Do not run another fan utility concurrently to troubleshoot.

Build verification used an isolated Windows named pipe and a simulated Type2 EC; no driver, service registration, or real EC access occurred on the build host. The installed service, strict EC reads, GUI telemetry, and response/hand-back of this release still need acceptance on the actual laptop.
