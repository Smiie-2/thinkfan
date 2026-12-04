# ThinkFan handover — live WinUI dashboard

This branch (`feat/live-winui`) holds the completed live WinUI 3 dashboard and Windows service package (`0.4.0`), verified against the isolated `ThinkFan.Fixture` simulated EC on the build host. Acceptance on the actual ThinkPad E14 Gen 6 (`21M7CTO1WW`, BIOS `R2JET48W(1.25 )`) is still required before production use.

## Where to start

- `feat/live-winui`: latest work, based on `a7ce97a`. The WinUI 3 dashboard (`src/ThinkFan.App`) is connected to the Windows service over named-pipe IPC (`src/ThinkFan.Ipc`, `src/ThinkFan.Service`). Packaging scripts and prerequisites are in `release/`.
- `feat/real-service`: 0.3.0 service and interim WinForms desktop app (`a7ce97a` fixed `Install.ps1` / `Uninstall.ps1` elevation detection).
- `feat/write-test`: `31d39a5`, guarded one-shot hardware validation. `feat/service`: initial service and read-only probe. `feat/mvp`: original simulator-based dashboard. `main`: original spec; no feature branch has been merged into it.

## Hardware evidence and established limits

- Target: ThinkPad E14 Gen 6, `21M7CTO1WW`, BIOS `R2JET48W(1.25 )`. Signed `LpcACPIEC.bin` / `ACPI_EC_TYPE2` worked through existing PawnIO; Type1 was refused. Do not install another driver, relax the machine check, or run hardware commands on the development desktop.
- Prior laptop write test verified levels `2` (~2800 RPM), `5` (~3700 RPM), and BIOS Auto (`0x80`, ~2700 RPM). In this branch the service allowlist is expanded to `0–7` and Disengaged (`0x40 = 64`), plus `0x80` reserved for BIOS hand-back. Test `0` (fan off) and `0x40` (disengaged max speed) carefully under observation on the laptop first. Do not run TPFanControl alongside ThinkFan.
- Preserve the named-pipe ACL, trusted dependency paths, protected install folder, telemetry gating, `100 °C` emergency BIOS fallback, and no automatic mode takeover. Hard-kill/power-loss recovery is not guaranteed.

## Live WinUI release build & verification

- **Full EC fan levels (`0–7` + `0x40` Disengaged):**
  - `ReleaseEcTransport` and `FanSession` permit levels `0–7`, `0x40` (`AllowFullSpeedLevel = true`, written via `FanLevel.FromRaw`), and `0x80` (BIOS hand-back). Intentional level `0` allows `0 RPM` without triggering the 5-second low-RPM stall check, while levels `> 0` still hand back to BIOS on stall and all modes hand back to BIOS at `100 °C` (emergency security fallback so quieter firmware curves do not override high fan speeds at normal warm loads).
  - `DashboardPage` provides a `0–7` + `Disengaged · max (0x40)` Manual override grid, 7 fan-level pips, and `HistoryChart` level axis (`0`, `4`, `7`, `D`).
- **FanControl-style multi-point `%` curve editor & backend translator:**
  - `FanCurvePolicy` (`src/ThinkFan.Ipc/FanCurvePolicy.cs`) validates multi-point curves (`2–20` points, `20–120 °C`, `0–100 %`, `0–10 °C` downward hysteresis), interpolates piecewise linearly, and maps `0–100 %` cleanly across all 9 EC states (`0–7` and `0x40`).
  - `CurveEditor` and `CurvesPage` render the `20–120 °C` / `0–100 %` / `L0–DIS` graph with live EC step preview, dashed live operating-point ring, `100 °C` failsafe band, click-to-add / drag / right-click-remove handles, Hysteresis `-/+` steppers, and a Selected Point bar (`Temp -/+`, `Speed -/+`, translated EC readout, `Remove`).
- **Resolved Manual-profile observation & stability fixes:**
  - Verified at protocol level and end-to-end in the packaged WinUI app that choosing a profile while in Manual mode preserves Manual ownership and level without handing back to firmware.
  - `FanServiceSession` sends an initial heartbeat immediately on connect and surfaces clean startup-grace/disconnect states; `App.CreateFixtureSession()` creates a fresh client per reconnect; `ServiceFanBackend` and ViewModels marshal all updates to the UI thread, surface real safety notices while ignoring `"BIOS requested"`, sync curve saves across Dashboard/Curves/Profiles, and dispose the pipe on window close.
  - **Service startup race fix (`RequireOutputBufferFull = false`):**
    - `HardwareWorker` sets `RequireOutputBufferFull = false` (matching `EcTransportOptions` default and TPFanCtrl2 `STRICT_EC_READ_OBF_HANDLING = false`), avoiding the OBF race with Windows' ACPI EC driver that caused `AcpiEcTransport.Open()` timeouts on service startup.
  - **Portable ThinkPad Hardware Discovery Probe (`ThinkFan.Probe` + `release/probe/` + `release/BuildProbe.py`):**
    - Self-contained `ThinkFan-Probe-0.4.1-win-x64.zip` (`Run-Probe.cmd` / `Run-Probe.ps1`) probes both `ACPI_EC_TYPE1` (`LpcThinkpadEC.bin`) and `ACPI_EC_TYPE2` (`LpcACPIEC.bin`), reads all 12 TPFC sensor slots (`0x78–0x7F` + `0xC0–0xC3`), `0x2F`, `0x31`, fan RPM, and thermal services (`LITSSVC`, etc.), and supports a disclaimer-gated (`YES`) guarded write test (`2`, `5`, `0x80` + `0x31` Fan 2 check) with zero PII in reports.
  - **All-in-one self-contained native Windows installer (`release/ThinkFan.iss` + `release/BuildInstaller.py` + `InstallConfigurator`):**
    - `ThinkFan-E14Gen6-0.4.1-Setup.exe` (`Inno Setup 6.7.3`) bundles self-contained `ThinkFan.App` (`.NET 10` + Windows App Runtime `1.8` via `WindowsAppSDKSelfContained=true`), self-contained `ThinkFan.Service`, official pinned signed `LpcACPIEC.bin` (`0.2.12`, SHA-256 `c38fd116e7aff4d1fdb0a494e296be0a6708e5a22fc72f14587442fb7f8f7906`), and official signed `PawnIO_setup.exe` (`2.2.0.0`, `WinVerifyTrust` + SHA-256 `1f519a22e47187f70a1379a48ca604981c4fcf694f4e65b734aaa74a9fba3032`).
    - On the target ThinkPad E14 Gen 6, Setup silently installs PawnIO if absent, runs `ThinkFan.Service.exe --configure-install <live|readonly>` (staging `PawnIOLib.dll`, verifying `LpcACPIEC.bin`, locking `Program Files\ThinkFan` ACLs, writing `client.sid` & `control.mode`), registers and starts `ThinkFan` (`start= auto`), verifies IPC + BIOS (`0x80`) via `ThinkFan.App.exe --check` as the interactive user, and supports clean uninstall from Windows Settings.
- **Build & test results:**
  - `dotnet build src/ThinkFan.App/ThinkFan.App.csproj -c Release -r win-x64 -warnaserror`: `0` warnings, `0` errors.
  - `dotnet build ThinkFan.sln -c Release -warnaserror`: `0` warnings, `0` errors.
  - `dotnet test ThinkFan.sln -c Release --no-build`: `173/173` passed (`99` Core, `20` IPC, `8` Probe, `46` Service), `0` skipped.
  - Installer artifact: `artifacts/ThinkFan-E14Gen6-0.4.1-Setup.exe` (`65,752,618` bytes, SHA-256 `272eb9d84409eeb6375cef4b1c813318dea3ff252ba8d42ac1c1a8891362b3f7`).
  - Probe artifact: `artifacts/ThinkFan-Probe-0.4.1-win-x64.zip` (`7` entries, `35,170,291` bytes, SHA-256 `ce515c58744ee07d3564f406fbbb294fe907c7a70d9e25cafedc9d46a74914f0`).
  - Self-contained UI smoke run (`ThinkFan.App.exe` from the staged self-contained payload + `ThinkFan.Fixture`) passed `--check` exit `2`, live BIOS (`34 °C`, `0x80`), Manual `0` (6s without stall), Manual `3` (`2,152 RPM`), Manual `Disengaged (0x40)`, Manual-mode profile selection (`active: Performance`), curve edit save + Smart `Level 4` (`3,787 RPM`) translation, verified `BIOS` hand-back (`0x80`), disconnect degradation, and reconnect without takeover.
  - Extracted `ThinkFan-Probe` ZIP offline smoke test (`Run-Probe.ps1 -Simulate`) passed both read-only and disclaimer-confirmed (`YES`) write-test runs (`Schema=2`, `BiosHandbackVerified=True`, `RpmResponded=True`, `Steps=3`, zero PII leaks).

## Laptop acceptance steps

1. Close any other fan utility (TPFanControl, FanControl, etc.). Download and run **`ThinkFan-E14Gen6-0.4.1-Setup.exe`** on the ThinkPad E14 Gen 6 (`21M7CTO1WW`, BIOS `R2JET48W(1.25 )`). No separate .NET, Windows App Runtime, or PawnIO install is needed. If `0.3.0` was previously installed manually, return to BIOS and uninstall it first.
2. Allow UAC elevation for Setup (keep **Read-only monitoring mode** unchecked for fan control). Setup installs PawnIO if missing, starts `ThinkFan`, and runs `--check` automatically before finishing.
3. Launch **ThinkFan** from the Start Menu **without elevation**, confirm `Firmware in control` (`0x80`) and live temperatures, test Manual levels (`2`, `5`, then `1–7` / `0` / `0x40` under observation), test `%` curve edits in Smart mode, and confirm clean return to `BIOS` (`0x80`) before closing. See `release/README.md` for full safety and uninstall instructions.
