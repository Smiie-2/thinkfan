# ThinkFan handover — live WinUI dashboard

Development was paused at the owner's request. This branch is a checkpoint, not a production release or proof of a successful install on the ThinkPad.

## Where to start

- `feat/live-winui`: latest work, based on `a7ce97a`. The original WinUI 3 dashboard (`src/ThinkFan.App`) is connected to the Windows service over named-pipe IPC (`src/ThinkFan.Ipc`, `src/ThinkFan.Service`). Start here to finish the dashboard. The Windows-only packaging scripts and prerequisites are in `release/`.
- `feat/real-service`: 0.3.0 service and interim WinForms desktop app. `42855f5` passed a Release build and 133 tests, including an isolated Windows named-pipe run with a simulated EC. `a7ce97a` corrects `Install.ps1` and `Uninstall.ps1`: .NET's `IsInRole('Administrator')` picked the string overload and returned false for an elevated token. The enum overload was verified against the Administrators SID in Windows PowerShell. The corrected ZIP was built and archive-checked; successful installation on the laptop has not been confirmed.
- `feat/write-test`: `31d39a5`, guarded one-shot hardware validation. `feat/service` holds the initial service and read-only probe. `feat/mvp` holds the original simulator-based dashboard. `main` is the original spec; no feature branch has been merged into it.

## Hardware evidence and established limits

- Target: ThinkPad E14 Gen 6, `21M7CTO1WW`, BIOS `R2JET48W(1.25 )`. Signed `LpcACPIEC.bin` / `ACPI_EC_TYPE2` worked through existing PawnIO; Type1 was refused. Do not install another driver, relax the machine check, or run hardware commands on the development desktop.
- Laptop write test: BIOS Auto began at 3000 RPM; level 2 read back correctly and settled at 2800 RPM; level 5 read back correctly and settled at 3700 RPM. BIOS Auto (`0x80`) read back correctly and returned to 2700 RPM. The one-shot test's 70 °C preflight is not a production startup limit. Do not run TPFanControl alongside ThinkFan.
- Preserve the named-pipe ACL, trusted dependency paths, protected install folder, telemetry gating, bounded levels 2/5, BIOS fallback, and no automatic mode takeover. Hard-kill/power-loss recovery is not guaranteed.

## Live WinUI checkpoint

The source includes the real IPC backend, a live history graph with no seeded data, disconnected state, periodic heartbeat and reconnect without takeover, BIOS/Smart/Manual modes, and a bounded boost-threshold editor. Inspect `src/ThinkFan.App/Backends/ServiceFanBackend.cs`, `src/ThinkFan.Ipc/FanServiceSession.cs`, `src/ThinkFan.Service/FanSession.cs`, and the associated IPC tests. `tests/ThinkFan.Fixture` is for isolated simulated IPC smoke tests only. Demo-only controls are intentionally marked unavailable. The WinUI entry point is `ThinkFan.App.exe`.

A `ThinkFan-E14Gen6-0.4.0-win-x64.zip` candidate existed at the pause and passed ZIP integrity verification. It is not an approved release. SHA-256: `a5b2cebeb12fa32cad584e1a235df73aae7fe903495d332eb66d8d0c119f016e`. The package's README describes a fixture-based UI smoke; treat that as build-side evidence, not laptop acceptance. Before shipping, tie a fresh package and test results to the pushed source.

**Open issue from the interrupted smoke test:** The worker reported live telemetry, mode changes, and BIOS hand-back on the simulated fixture, but choosing a profile while in Manual appeared to return control to firmware. This is an unconfirmed observation, not a diagnosis. Reproduce at the protocol level and compare the profile, requested mode, actual ownership, and any safety reason before changing behavior.

## Resume and verify

1. Check out `feat/live-winui`. Use Windows x64 with .NET 10 SDK and Windows App SDK 1.8 tooling. From the repo root run `dotnet test ThinkFan.sln -c Release` and `dotnet build ThinkFan.sln -c Release -warnaserror`. On the previous development host the .NET 10 SDK was under `.dotnet-sdk` in the user home, rather than the default SDK on PATH.
2. Publish with `python -I release/Package.py --dotnet <path-to-dotnet.exe>`. Validate archive, PowerShell syntax, WinUI launch and the installer health-check command against the isolated fixture before using the laptop. Check the original dashboard renders live readings and graph, mode/profile commands, threshold validation, and safe disconnect/reconnect behavior. Never start a hardware service on the build host.
3. On the ThinkPad use the machine-wide .NET 10 Desktop Runtime x64 and Windows App Runtime 1.8 x64, existing trusted PawnIO files, and elevated **64-bit Windows PowerShell** for install. If 0.3.0 is installed, return to BIOS, close it, and uninstall before installing the next build. Then launch the app normally and confirm BIOS ownership and live readings before trying levels 2/5 and returning to BIOS. See `release/README.md` for exact prerequisites and recovery. Installation, live WinUI control, and hand-back from the complete application still need acceptance on the laptop.
