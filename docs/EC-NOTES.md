# EC notes — what TPFanCtrl2 actually does, and what this project does instead

**Release note:** The historical Core/reference behavior below is not the shipping E14 service policy. The laptop subsequently demonstrated Type2Classic / `LpcACPIEC` only, with control values 2 and 5 and verified BIOS return at `0x80`. See the [release README](../release/README.md) for the actual model/BIOS gate, write allowlist and fallback limits.

Everything below is derived from source read at these exact tags/commits (fetched from
`raw.githubusercontent.com`, never executed, never built):

| Ref | What it is | Path prefix used |
|---|---|---|
| `Shuzhengz/TPFanCtrl2` tag **2.3.3** | the version the SPEC says is known to control the E14 Gen 6's fan | `fancontrol/` |
| `mews-se/TPFanCtrl2` branch `main` (v2.7.x) | PawnIO backend + the ThinkPad 0x1600 window | `fancontrol/` |
| `scorpion421/TPFanCtrl2---Fan-Control-Plugin` branch `main` | C#/PawnIO cross-check of the register map | `FanControl.ThinkPad/` |

Line numbers below are `file:line` in the cited tag. Local read-only copies of the reference
sources were kept under the Hermes scratch dir while writing this (`.../tpfan-ref/{v233f,mewsf,scorp}`).

---

## 1. EC access method — the important finding

**TPFC 2.3.3 uses the ACPI EC ports, and prefers the ThinkPad window at `0x1604`/`0x1600`.**
It is *port IO*, not a driver mailbox, and not the 0x1610 TWR mailbox by default.

`fancontrol/portio.cpp:22-28`:

```cpp
// V0.6.3+ V.2.2.0+
constexpr auto ACPI_EC_TYPE1_CTRLPORT = 0x1604;
constexpr auto ACPI_EC_TYPE1_DATAPORT = 0x1600;
// V0.6.2 final
constexpr auto ACPI_EC_TYPE2_CTRLPORT = 0x66;
constexpr auto ACPI_EC_TYPE2_DATAPORT = 0x62;
```

`fancontrol/portio.cpp:71-91`: on the first access it selects **TYPE1 (0x1604/0x1600)**; if the
IBF/OBF wait times out it flips to **TYPE2 (0x66/0x62)** and returns `false` so the caller retries.
So both layouts are known, and TYPE1 is the default on the versions that matter here. The ECDT on
the target laptop advertises 0x62/0x66, but TPFC's own probe order puts 0x1604 first — consistent
with the SPEC's note that PawnIO's `LpcThinkpadEC` (0x1600 window) is what actually answers.

**2.3.3 does not use the 0x1610/0x161F TWR mailbox for temperatures.** It has that path
(`UseTWR`, `fancontrol/fanstuff.cpp:742-840`) but `UseTWR` is initialised to `0`
(`fancontrol/fancontrol.cpp:91`) and only the older `0x1604`/`0x1600` byte protocol is used for
registers. The TWR path in 2.3.3 also has a latent bug (`SensorName[9..11]` assigned from a
`char`), which is another reason not to copy it.

**mews-se v2.7.0** (`fancontrol/portio.cpp:41-52`) keeps the same two layouts, adds a
`PortAccess_AllowsPort` filter so it never tries a layout its backend cannot reach, drains a stale
output byte before each transaction (`portio.cpp:239-256`), and adds an optional strict OBF wait
that is **off** by default (`STRICT_EC_READ_OBF_HANDLING = false`, `portio.cpp:96`). Its comment at
`portio.cpp:34-38` records the cross-model finding: the EC command set is identical on a P53
(0x1600) and a T430 (0x62/0x66), only the port addresses differ; burst mode is not supported on
these machines.

### Command set (identical in both layouts)

`fancontrol/portio.cpp:31-40`:

| Constant | Value | Meaning |
|---|---|---|
| `ACPI_EC_FLAG_OBF` | 0x01 | output buffer full |
| `ACPI_EC_FLAG_IBF` | 0x02 | input buffer full |
| `ACPI_EC_FLAG_CMD` | 0x08 | last byte was a command |
| `ACPI_EC_COMMAND_READ` | 0x80 | write to **control** port to start a read |
| `ACPI_EC_COMMAND_WRITE` | 0x81 | write to **control** port to start a write |
| `ACPI_EC_BURST_ENABLE` / `DISABLE` | 0x82 / 0x83 | unused (unsupported on these ECs) |
| `ACPI_EC_COMMAND_QUERY` | 0x84 | unused |

Read sequence (`portio.cpp:68-116`):
`wait(IBF|OBF clear)` → `ctrl←0x80` → `wait(IBF clear)` → `data←offset` → `wait(IBF clear)` → read `data`.

Write sequence (`portio.cpp:121-158`):
`wait(IBF|OBF clear)` → `ctrl←0x81` → `wait(IBF clear)` → `data←offset` → `wait(IBF clear)` →
`data←value` → `wait(IBF clear)`.

Wait implementation (`portio.cpp:45-63`): poll the control port every **10 ms** for up to **1000 ms**.

### What this project does (`src/ThinkFan.Core/Ec/AcpiEcTransport.cs`)

1. Same port layouts, same preference order (0x1604/0x1600 first, then 0x66/0x62).
2. Same command bytes and handshake.
3. **Difference 1 — failures throw.** TPFC returns `false` and lets its caller retry
   (`fanstuff.cpp:647-650`); here a timeout is an `EcTimeoutException` carrying the register and the
   failed step, so nothing upstream can treat a failed read as a valid sample. `ReadSnapshot()` returns
   either a complete snapshot or throws — never a partial one.
4. **Difference 2 — stale output is drained** before each transaction (`WaitForControllerReady`),
   copied from mews-se's 2.7.0 recovery path, because one aborted read otherwise poisons the next.
5. Same TPFC default of *not* requiring OBF before reading the data register
   (`EcTransportOptions.RequireOutputBufferFull = false`), with the strict path available.
6. Waits are bounded twice: by the injected clock **and** by a poll-count cap, so an injected
   frozen clock in a test cannot hang a caller.

---

## 2. Register map (single fan)

`fancontrol/fanstuff.cpp:23-29`:

```cpp
#define TP_ECOFFSET_FAN         (char)0x2F    // 1 byte (binary xyzz zzz)
#define TP_ECOFFSET_FANSPEED    (char)0x84    // 16 bit word, lo/hi byte
#define TP_ECOFFSET_TEMP0       (char)0x78    // 8 temp sensor bytes from here
#define TP_ECOFFSET_TEMP1       (char)0xC0    // 4 temp sensor bytes from here
#define TP_ECOFFSET_FAN_SWITCH  (char)0x31
#define TP_ECVALUE_SELFAN1      (char)0x0000
#define TP_ECVALUE_SELFAN2      (char)0x0001
```

| Register | Meaning | Evidence |
|---|---|---|
| `0x2F` | fan control: bit 7 = BIOS owns the fan; low bits = level | `fanstuff.cpp:23`, bit test at `:100`, `:113`; level printed as `fanctrl & 0x3F` at `:108`, `:118` |
| `0x31` | fan select for the shared RPM word (0 = fan 1, 1 = fan 2) | `fanstuff.cpp:27-29`, writes at `:657`, `:677`, `:433` |
| `0x84`/`0x85` | fan RPM, lo then hi byte | `fanstuff.cpp:24`, `:669`, `:689` |
| `0x78..0x7F` | 8 main temperature sensors | `fanstuff.cpp:25`, loop at `:704` |
| `0xC0..0xC3` | 4 extended temperature sensors | `fanstuff.cpp:26`, loop at `:721` |
| `0x80` control value | hand the fan back to the BIOS/EC auto curve | `fanstuff.cpp:264-265`, `:1332`, `:1366` |
| `0x40` control value | "extreme" level 64 | `TPFanControl.ini:226-232` — explicitly called possibly unsupported and **damaging** |

Cross-check: `scorpion421`'s C# plugin repeats the same constants
(`ThinkPadEC.cs:72-91`: `EC_FAN_CTRL 0x2F`, `EC_FAN_SWITCH 0x31`, `EC_FAN_RPM_LO 0x84`,
`EC_FAN_RPM_HI 0x85`, `EC_TEMP_BASE 0x78`, `EC_TEMP_EXT 0xC0`, `FAN_AUTO 0x80`).

### Sensor names

`fancontrol/fancontrol.cpp:104-119` maps sensor index → 3-letter name:
`cpu, aps, crd, gpu, bat, x7d, bat, x7f` then `bus, pci, pwr, xc3`.
A value of `0x80` (and anything `>= 128`) means "not present"
(`fanstuff.cpp:59`, `:155`); TPFC skips those when computing the max (`:56-82`).

### RPM plausibility

`fanstuff.cpp:129-131`: `if (fan1speed > 0x1fff) fan1speed = lastfan1speed;` — i.e. a 16-bit word
above `0x1FFF` is treated as garbage. This project reports it as `-1` (no reading) instead of
silently reusing a stale value, because the caller (UI) needs to know.

### The write dance (what must be written, in what order)

`fanstuff.cpp:431-462` (`SetFan`), abridged:

```cpp
for (int i = 0; i < 5; i++) {
    WriteByteToEC(TP_ECOFFSET_FAN_SWITCH, TP_ECVALUE_SELFAN1);
    WriteByteToEC(TP_ECOFFSET_FAN, fanctrl);
    Sleep(100);
    WriteByteToEC(TP_ECOFFSET_FAN_SWITCH, TP_ECVALUE_SELFAN2);
    WriteByteToEC(TP_ECOFFSET_FAN, fanctrl);
    Sleep(100);
    ReadByteFromEC(TP_ECOFFSET_FAN, &this->State.FanCtrl);   // verify fan 2
    ...
    WriteByteToEC(TP_ECOFFSET_FAN_SWITCH, TP_ECVALUE_SELFAN1);
    ReadByteFromEC(TP_ECOFFSET_FAN, &this->State.FanCtrl);   // verify fan 1
    if (fan1_ok && fan2_ok) break;
    Sleep(300);
}
```

Key points:

* The level is written **once per selected fan**, and the select register is toggled in between.
* TPFC writes the *same* level to both fans; there is no per-fan level.
* The result is **read back and compared**; up to 5 attempts, 300 ms apart. On a modern machine the
  read-back can legitimately fail because Intel DTT (`dptftcs`) or Lenovo LITSSVC rewrote `0x2F`
  in between.
* On "final" writes (BIOS hand-back) TPFC sets `FinalSeen` and refuses further changes
  (`fanstuff.cpp:469-470`).

**This project (single fan, per the SPEC):** only fan 1 is selected and written, the select register
is only written when it is not already 0, and the read-back verify + retry is preserved
(`src/ThinkFan.Core/Hardware/ThinkPadFan.cs`). The 0x40 level is refused unless
`ThinkPadFanOptions.AllowFullSpeedLevel` is set, because of the "damaging" warning.

### EC mutex

TPFC takes a **named mutex** around every EC transaction. Its default name is
`Access_Thinkpad_EC` (`fancontrol/winstuff.h:53`:
`MUTEXSEM(int state = FALSE, const char* name = "Access_Thinkpad_EC");`), and its own ini tells
other programs to acquire exactly that name (`TPFanControl.ini:23-27`). Its retry loop is 10 ×
100 ms (`fanstuff.cpp:581-592`).

`scorpion421`'s plugin uses `Global\Access_Thinkpad_EC` (`ThinkPadEC.cs:110`), i.e. the global
namespace of the same name.

The project spec asks for **`Global\Access_EC`**. This implementation takes *both*:
`Global\Access_EC` (the spec's name, first) and `Access_Thinkpad_EC` (the legacy name TPFC and
other ThinkPad tools already honour), always in that fixed order, released in reverse
(`src/ThinkFan.Core/Ec/EcMutexGate.cs`). Taking both is the only way to be compatible with the
legacy tool if it is still installed. Acquisition falls back to the session namespace when creating
a `Global\` object is not permitted.

---

## 3. What "0x80" means, and why the hand-back matters

`0x80` in `0x2F` does not stop the fan: it returns control to the EC firmware's own curve. TPFC
writes it when switching to BIOS mode (`fanstuff.cpp:264-265`), on lid close (`:1366`), on exit and
on `WM_ENDSESSION` (`:1332`, `:1407`), and it **refuses to exit** if that write cannot be verified
(`if (!this->ActiveMode || this->SetFan("On close", 0x80, true))`).

This project keeps that contract: `SafetyController.HandBack()` / `Shutdown()` retry the `0x80`
write, report `true` only when the EC confirmed it, and run from `Dispose()`.
An unconfirmed hand-back is recorded as a `hand-back-unconfirmed` event rather than hidden.
Process exit alone is not a power cycle and does not prove the EC returned to BIOS control.

## 4. Level semantics as TPFC documents them

From `TPFanControl.ini:219-232` and `:292-300`:

* The first `Level=` line is the "fan off" temperature; levels rise with temperature.
* `fan` values in the ini are written raw: `0..7`, `64` (=0x40 extreme), `128` (=0x80 BIOS).
* `Level=temp fan hystUp hystDown` — hysteresis belongs to the *destination* step:
  rising you need `temp >= step.temp + hystUp`, cooling you need `temp <= step.temp - hystDown`.
* TPFC warns "DO NOT HAVE HYSTERESIS OVERLAP WITH FAN TEMPS IN CONFIG"
  (`fanstuff.cpp:381-382`), because the downward scan picks the first step at/below the current
  temperature (`:364-372`), so a large `hystDown` delays entry into *that* step, not the one you
  think you are leaving.

`FanCurve`/`CurveEngine` reproduce this exactly, including the "no downward candidate ⇒ hold, not
off" behaviour that follows from `newfanctrl` staying `-1` (`fanstuff.cpp:347`, `:374-401`). On top
of it the engine adds a per-evaluation step cap (`MaxStepPerEvaluation`, default 2) and a
`MinTimeBetweenChanges` floor (default 1 s) so a jump from 0 to 7 does not become five EC
transactions in one tick. TPFC jumps straight to the target.

## 5. Modes

`fanstuff.cpp:241-311` (`HandleData`), matching TPFanControl.ini's `Active=`:

| Mode | TPFC behaviour | This project |
|---|---|---|
| BIOS (1) | write `0x80` **every cycle** while `State.FanCtrl != 0x080` | same (`FanController.RunCycle`) |
| Smart (2) | `SmartControl()` — curve + hysteresis | same, plus ramp smoother |
| Manual (3) | hold the level typed into the dialog; leave manual when `MaxTemp > ManModeExitInternal` | same, `FanControllerOptions.ManualExitTemperatureC` (default 80, matching `TPFanControl.ini:55`) |

`ManFanSpeed=` (default 7, `fancontrol/fancontrol.cpp:90`) seeds the manual level.

## 6. Safety behaviours TPFC has vs. what this project adds

| Behaviour | TPFC 2.3.3 | Here |
|---|---|---|
| EC read errors | counts them; over `MaxReadErrors` (default 10, `TPFanControl.ini:139`) switches to BIOS and exits (`fancontrol/fancontrol.cpp:1489-1491`) | `SafetyOptions.MaxConsecutiveReadFailures` (default 5) → hand back to BIOS, keep running |
| Exit / logoff | writes `0x80`, refuses to exit until verified (`:1332`, `:1407`) | `Shutdown()`/`Dispose()`, `true` only when confirmed |
| Lid close | forces BIOS mode, restores the previous mode on open (`fancontrol/fancontrol.cpp:1354-1384`) | not in Core (app/service concern) |
| 105 °C failsafe | **none** — a curve step with `fan 128` is the only escape hatch | `SafetyOptions.FailsafeTemperatureC = 105` → level 7, release at 95, and a new `FanOwner.Failsafe` state the UI can show |
| Watchdog re-assert | **none** | `SafetyOptions.WatchdogInterval = 3 s`: re-read `0x2F`, re-write the asserted level if something (DTT/LITSSVC) changed it |
| Heartbeat | **none** (single process owns the EC) | `HeartbeatTimeout = 15 s` → hand back to BIOS; needed because a separate service owns the EC in phase 3 |

The failsafe deliberately writes **level 7**, not `0x40`: TPFC's own ini calls 64 "possibly
unsupported and damaging". `SafetyOptions.AllowFullSpeedFailsafe` exists for a user who wants the
extreme level, off by default.

## 7. Things verified on this host vs. not

**Verified (compiled, unit-tested against the simulator):** the ACPI handshake, both port layouts,
timeouts on IBF stall and (in strict mode) OBF stall, stale-output recovery, the register map,
select-before-write ordering, RPM assembly and plausibility, sensor absent filtering, read-back
verify + retry, hysteresis including the no-candidate hold, ramp smoothing, all three modes,
105 °C failsafe engage/hold/release, watchdog re-assert after a simulated DTT steal, heartbeat loss,
EC fault hand-back, ini import including Fahrenheit detection, and settings JSON round-trip.

**Not verified — needs the laptop (phase 4/5 in the SPEC):**

1. **Which layout answers on the E14 Gen 6.** The ECDT advertises 0x62/0x66; TPFC prefers
   0x1604/0x1600. Both are tried here, but nobody has confirmed which one the firmware honours for
   *writes*. Do the read-only run first.
2. **Whether PawnIO's `LpcACPIEC.bin` or `LpcThinkpadEC.bin` loads.** The modules are allowlisted
   per port range and `LpcThinkpadEC` additionally only loads on a machine that reports a Lenovo
   ThinkPad and answers on 0x1604 (mews-se `pawnio/README.md`). `PawnIoPortIo` opens one module per
   port layout and probes with a status read, but has never run.
3. **Whether 0x2F on this machine needs the fan-2 leg too.** Single-fan mode is the SPEC's
   instruction; if the fan does not follow the level, mirroring the write (TPFC 2.3.3's behaviour,
   `SingleFan = false`) is the first thing to try.
4. **Whether the EC accepts level 0 (fan stop) on this model.** TPFC's curve starts at level 0, but
   some ECs floor at 1.
5. **The real DTT/LITSSVC cadence.** The simulator steals the fan every 6 s; the real interval is
   unknown, so the 3 s watchdog interval is a guess that assumes it is faster.
6. **RPM scaling.** The simulator's rpm-per-level table (`1400, 2000, … 5100`) is plausible, not
   measured.
7. **Whether `0x80` alone stops this EC from re-asserting a level.** If the firmware keeps a
   programmed level across `0x80` on some models, the hand-back needs a follow-up check.

## 8. How the real backend is kept off this machine

* `PawnIoPortIo` and `PawnIoNative` are only reachable from code that has decided real hardware is
  present. They are never referenced by any test: the suite builds rigs from
  `SimulatedEc`/`FakeEcTransport`/`SimulatedPortIo` only.
* `PawnIoPortIo` is constructor-guarded: a missing module throws `EcNotAvailableException` *before*
  `pawnio_open`, and a failed load or failed status probe closes the handle immediately.
* One test asserts a bogus module path fails without touching a port
  (`HardwareBackendSafetyTests.Constructing_the_pawn_io_backend_does_not_touch_hardware_when_the_path_is_bogus`).
* Tests never create the real `Global\Access_EC` mutex: `EcTransportOptions.UseEcMutex = false`
  everywhere except the two dedicated `EcMutexGate` tests, which use an explicit private gate.
* Nothing in this project installs, starts or stops a service, loads a driver, or opens `\\.\PawnIO`.
