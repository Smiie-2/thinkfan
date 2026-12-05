# ThinkFan

Cross-platform fan control for ThinkPads (**Windows x64** and **Linux x64**), built around a unified Avalonia 12 (`FluentAvaloniaUI`) desktop app, a privileged background service, and native hardware backends (`PawnIO` on Windows, `thinkpad_acpi` + kernel watchdog on Linux).

I built this because the stock fan curve on my ThinkPad E14 Gen 6 waits too long to spin up and I wanted something cleaner than TPFanControl's old UI.

## Supported models

Right now ThinkFan only runs on:

- **ThinkPad E14 Gen 6** (model `21M7CTO1WW`, BIOS `R2JET48W (1.25)`), Windows x64 and Linux x64, single fan

The service checks the machine model and BIOS version at startup (via WMI on Windows and `/sys/class/dmi/id` on Linux) and refuses to run on anything else. That lock is intentional: EC register layouts vary across ThinkPad generations and BIOS revisions, and guessing on untested hardware is a bad idea.

## Adding support for your ThinkPad

If you have another Windows x64 or Linux x64 ThinkPad and want it added, grab the probe package (`ThinkFan-Probe-0.5.1-win-x64.zip` or `ThinkFan-Probe-0.5.1-linux-x64.tar.gz`) from Releases (or build it yourself below):

- **Windows:** Extract the ZIP, close other fan utilities, and double-click `Run-Probe.cmd`.
- **Linux:** Extract the tarball (`tar -xzf ThinkFan-Probe-0.5.1-linux-x64.tar.gz`), stop other fan daemons (`thinkfan`, `zcfan`, `nbfc_service`), and run `sudo ./run-probe.sh`.

Both probes run a read-only pass first, optionally run a `YES`-confirmed guarded write test (levels `2` and `5`, verifying BIOS `0x80` / `auto` hand-back), and strip PII (serial numbers, UUIDs, hostnames, usernames, MAC addresses) from the generated `.md` / `.zip` reports.

## What works (and what doesn't yet)

- **BIOS mode (`0x80` / `auto`)**: default state on launch; hands control completely to firmware.
- **Smart mode**: multi-point `%` fan curves (`20`–`120 °C`, `0`–`100 %`, `0`–`10 °C` hysteresis) per profile (`Silent`, `Balanced`, `Performance`), mapped onto EC levels `0`–`7` and Disengaged (`0x40`).
- **Manual mode**: hold any EC level from `0` (off) through `7`, or `0x40` (Disengaged / full speed).
- **Live telemetry**: CPU temperature, hottest valid sensor, fan RPM, active level, and who currently owns the fan.

Not implemented yet:

- Automation rules (AC/battery, per-process profiles)
- CSV logging page
- Tray icon and start-with-OS toggles

## Install (E14 Gen 6)

### Windows
Download and run `ThinkFan-E14Gen6-0.5.1-Setup.exe` from Releases (bundles `.NET 10`, signed `LpcACPIEC.bin`, and `PawnIO_setup.exe`). Open **ThinkFan** from the Start Menu without elevation.

### Linux
Download either `thinkfan_0.5.1_amd64.deb` (Debian/Ubuntu) or `ThinkFan-E14Gen6-0.5.1-linux-x64.tar.gz` (any distro with `systemd`):

```bash
# Tarball install
tar -xzf ThinkFan-E14Gen6-0.5.1-linux-x64.tar.gz
cd ThinkFan-E14Gen6-0.5.1-linux-x64
sudo ./install.sh
```

`install.sh` configures `/etc/modprobe.d/thinkpad_acpi.conf` (`options thinkpad_acpi fan_control=1`), writes `/etc/thinkfan/{control.mode,client.uid,client.gid}`, enables `thinkfan.service`, and runs `ThinkFan.App --check` as your desktop user.

For full install details and troubleshooting, see [release/README.md](release/README.md).

## How it works and safety limits

Hardware access is split from the UI on both platforms:

- **Windows:** `ThinkFan.Service` runs as `LocalSystem`, verifies WMI model/BIOS and install ACLs, opens signed PawnIO `LpcACPIEC`, and serves an SDDL-protected named pipe restricted to the installing user's SID.
- **Linux:** `ThinkFan.Service` runs as a hardened `systemd` service (`root`), verifies `/sys/class/dmi/id` model/BIOS, drives `/proc/acpi/ibm/fan` + `thinkpad` hwmon via `thinkpad_acpi`, arms the kernel `watchdog 15` fail-safe while owning the fan, and serves `/run/thinkfan/thinkfan.sock` with `SO_PEERCRED` UID verification.
- **UI (`ThinkFan.App`):** Unprivileged Avalonia 12 (`FluentAvaloniaUI`) desktop app on both OSes.

Safety behavior:

- The service starts in BIOS mode (`0x80` / `auto`) and keeps a 5-second heartbeat lease with the UI.
- Closing the app, losing the connection/heartbeat, stopping the service, or hitting `105 °C` hands control back to BIOS (`0x80` / `auto`). On Linux, `thinkpad_acpi`'s kernel watchdog also restores `auto` within 15 seconds even on `SIGKILL`.

## Building from source

Requires the **.NET 10 SDK** (and Python 3 for release scripts; Inno Setup 6 on Windows for `Setup.exe`; `dpkg-deb` / `appimagetool` on Linux for `.deb` / `AppImage`).

```bash
# Build & test on Windows or Linux
dotnet build ThinkFan.sln -c Release -warnaserror
dotnet test ThinkFan.sln -c Release --no-build
```

Release packaging:

```powershell
# Windows
python release/BuildInstaller.py --dotnet "$env:USERPROFILE\.dotnet\dotnet.exe" --version 0.5.1
python release/BuildProbe.py --rid win-x64 --dotnet "$env:USERPROFILE\.dotnet\dotnet.exe" --version 0.5.1
```

```bash
# Linux
python3 release/BuildLinux.py --version 0.5.1
python3 release/BuildProbe.py --rid linux-x64 --version 0.5.1
```
