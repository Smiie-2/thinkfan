# ThinkFan

Windows fan control for ThinkPads, built around a WinUI 3 app, a separate Windows service, and the signed [PawnIO](https://github.com/namazso/PawnIO) driver (no WinRing0).

I built this because the stock fan curve on my ThinkPad E14 Gen 6 waits too long to spin up and I wanted something cleaner than TPFanControl's old UI.

## Supported models

Right now ThinkFan only runs on:

- **ThinkPad E14 Gen 6** (model `21M7CTO1WW`, BIOS `R2JET48W (1.25)`), Windows x64, single fan

The service checks the WMI model and BIOS version at startup and refuses to run on anything else. That lock is intentional: EC register layouts vary across ThinkPad generations and BIOS revisions, and guessing on untested hardware is a bad idea.

## Adding support for your ThinkPad

If you have another Windows x64 ThinkPad and want it added, grab `ThinkFan-Probe-0.4.1-win-x64.zip` from Releases (or build it yourself below) and run the probe tool:

1. Extract the whole ZIP somewhere on your ThinkPad.
2. Close any other fan utilities first (TPFanControl, FanControl, NBFC, including tray icons/services).
3. Double-click `Run-Probe.cmd` and allow elevation.
4. If PawnIO isn't installed yet, the script asks before installing the bundled signed driver. You can decline if you only want a WMI report.
5. It runs a read-only EC scan first across both ThinkPad EC port layouts (`0x1604`/`0x1600` via `LpcThinkpadEC.bin` and `0x66`/`0x62` via `LpcACPIEC.bin`), reading the 12 TPFanControl sensor slots (`0x78`–`0x7F`, `0xC0`–`0xC3`), registers `0x2F` and `0x31`, fan RPM, and running thermal services.
6. If the read-only pass comes back clean, it shows a short warning and lets you optionally type `YES` to test guarded fan levels `2` and `5` (never `0` or `0x40`), check `0x31` for a second fan, and verify BIOS hand-back (`0x80`).
7. Open an issue at <https://github.com/Smiie-2/thinkfan/issues> and paste the generated `.md` report and/or attach the `.zip` from the `reports\` folder.

Generated reports strip serial numbers, SMBIOS UUIDs, computer hostnames, Windows usernames, MAC addresses, and user-profile paths. If you only installed PawnIO to run the probe, you can remove it afterwards from Windows Settings -> Apps -> Installed apps.

## What works (and what doesn't yet)

Working in `0.4.1`:

- **BIOS mode (`0x80`)**: default state on launch; hands control completely to firmware.
- **Smart mode**: multi-point `%` fan curves (`20`–`120 °C`, `0`–`100 %`, `0`–`10 °C` hysteresis) per profile (`Silent`, `Balanced`, `Performance`), mapped onto EC levels `0`–`7` and Disengaged (`0x40`).
- **Manual mode**: hold any EC level from `0` (off) through `7`, or `0x40` (Disengaged / full speed).
- **Live telemetry**: CPU temperature (EC `0x78`), hottest valid EC sensor, fan RPM, active level, and who currently owns the fan. If the service isn't reachable, the UI shows a disconnected state rather than stale numbers.

Not implemented yet:

- Automation rules (AC/battery, per-process profiles)
- CSV logging page
- Tray icon and start-with-Windows toggles

Those pages/toggles are currently labelled as unfinished in the UI.

## Install (E14 Gen 6)

Download and run `ThinkFan-E14Gen6-0.4.1-Setup.exe` from Releases.

The installer is self-contained and bundles the `.NET 10` runtime, Windows App Runtime 1.8, the pinned signed `LpcACPIEC.bin` module, and `PawnIO_setup.exe` (installed silently if PawnIO isn't already present). Close TPFanControl, FanControl, or any other fan utility before installing.

During setup you can optionally check **Read-only monitoring mode** to disable all EC fan writes (`control.mode = readonly`).

Once installed, open **ThinkFan** from the Start Menu normally without elevation. It always starts in BIOS mode (`0x80`) and won't take over the fan until you pick Smart or Manual.

To remove it, switch back to BIOS mode, close the app, and uninstall **ThinkFan** from Windows Settings -> Apps -> Installed apps. Uninstalling stops and removes the `ThinkFan` service and `C:\Program Files\ThinkFan`, and leaves the shared PawnIO driver alone.

For full install details and troubleshooting, see [release/README.md](release/README.md).

## How it works and safety limits

Hardware access is split from the UI:

- `ThinkFan.Service` runs as `LocalSystem`, verifies the machine/BIOS and install directory ACLs, opens the signed PawnIO `LpcACPIEC` module, and owns all EC reads and writes.
- `ThinkFan.App` is a normal unprivileged WinUI 3 desktop app that talks to the service over a named pipe restricted to the installing user's Windows SID.

Safety behavior:

- The service starts in BIOS mode (`0x80`) and keeps a 5-second heartbeat lease with the UI.
- Closing the app, losing the connection/heartbeat, stopping the service, or hitting the `100 °C` critical temperature threshold drops takeover and hands control back to BIOS (`0x80`).
- Be careful with Manual level `0` (fan off) and `0x40` (disengaged). A hard crash, driver hang, or sleep/hibernation transition can still interrupt automatic hand-back, so switch to BIOS before sleeping the laptop, and restart normally if ownership ever looks wrong.

The EC register and protocol notes (checked against TPFanCtrl2) live in [docs/EC-NOTES.md](docs/EC-NOTES.md).

## Building from source

Requires Windows x64 and the .NET 10 SDK. Packaging the installer or probe ZIP also uses Python 3 (and Inno Setup 6 for `Setup.exe`).

```powershell
# Build solution and WinUI 3 app
dotnet build ThinkFan.sln -c Release
dotnet build src/ThinkFan.App/ThinkFan.App.csproj -c Release -r win-x64

# Run unit tests (uses a simulated EC; never touches real hardware or drivers)
dotnet test ThinkFan.sln -c Release
```

To build the release packages locally:

```powershell
python release/BuildInstaller.py --dotnet "C:\Program Files\dotnet\dotnet.exe" --version 0.4.1
python release/BuildProbe.py --dotnet "C:\Program Files\dotnet\dotnet.exe" --version 0.4.1
```

Outputs land in `artifacts/`.

## Credits

The ThinkPad EC register map and protocol details owe a lot to:

- [Shuzhengz/TPFanCtrl2](https://github.com/Shuzhengz/TPFanCtrl2)
- [mews-se/TPFanCtrl2](https://github.com/mews-se/TPFanCtrl2)
- [scorpion421/TPFanCtrl2---Fan-Control-Plugin](https://github.com/scorpion421/TPFanCtrl2---Fan-Control-Plugin)
- [namazso/PawnIO](https://github.com/namazso/PawnIO) and [PawnIO.Modules](https://github.com/namazso/PawnIO.Modules)
