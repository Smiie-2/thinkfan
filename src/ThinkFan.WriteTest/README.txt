ThinkFan Write Test — one-shot fan control check
================================================

WHAT THIS DOES
--------------
This program asks the ThinkPad's embedded controller (EC) to run the fan at two
known speeds and checks whether the fan actually changes speed. It writes only
three values to the fan control register (0x2F): level 2, level 5, and 0x80
("BIOS auto"). It never writes level 64 (0x40), which some ThinkPad firmware
treats as unsupported or damaging.

Total run time is about one minute:

  level 2       20 seconds
  level 5       20 seconds
  BIOS auto     15 seconds, then verified once more

At the end the fan is always handed back to the BIOS, so normal temperature
control is restored. That hand-back also runs if you press Ctrl+C or if the
program crashes.

Before you start
----------------
1. Copy this whole folder to the laptop. Do not separate the files: the program
   needs these next to the .exe:

       ThinkFan.WriteTest.exe
       LpcACPIEC.bin
       LpcThinkpadEC.bin
       PawnIOLib.dll

   (PawnIO itself must already be installed and its service running. If it is not
   installed, install it from pawnio.eu first — the program cannot reach the EC
   without it.)

2. Close TPFanControl (or any other fan tool). Two programs writing the fan at
   once fight over the EC; the test refuses to start if TPFanControl is running.

3. Plug the laptop in.

4. Do NOT run a game, a benchmark, a build or a video export while the test runs.
   The test aborts and hands the fan back if any temperature reaches 75 °C, and a
   heavy load makes that likely. The point is to watch the fan respond to a
   command, not to stress the machine.

5. Let the laptop cool to below 70 °C. The test refuses to start if the hottest
   sensor reads 70 °C or more.

HOW TO RUN
----------
1. Right-click ThinkFan.WriteTest.exe and choose "Run as administrator".
   Windows will ask for permission. The EC is only writable from an elevated
   process; without this the program exits with a clear message and writes
   nothing.

2. Read the summary it prints. It shows the transport it is using, the starting
   fan state, and the plan.

3. Type YES and press Enter. Anything else cancels without touching the fan.

4. Leave the laptop alone for about a minute. You should hear the fan speed up
   once, speed up further, then settle back to however the BIOS wants to run it.
   If the fan never changes pitch, that is a real result: send the report back
   anyway.

WHAT YOU GET
------------
Two files appear in the folder you ran it from:

  write-test-report.json   the full record: every sample, every step, verdicts
  write-test-report.zip    a zip containing that json

Send write-test-report.zip back. The report includes:

  - the laptop model and BIOS version
  - which EC transport answered (the internal port layout, and the PawnIO module)
  - the fan state before anything was written
  - for each step: the level requested, whether the write was acknowledged, what
    the EC read back, RPM minimum/maximum, temperatures, and any errors
  - whether the fan followed each step, and why
  - whether the final hand-back to BIOS was confirmed
  - an overall verdict: "fan controllable", "not controllable", or
    "aborted: <reason>"

READING THE VERDICT
-------------------
"fan controllable"
    The EC accepted both levels, and the fan speed moved in the expected
    direction by at least 300 RPM after each change. This is the result we want.

"not controllable"
    Everything ran, but the fan did not respond as expected — either the EC did
    not keep the level we wrote, or the speed did not change enough. The report
    says which. This is useful information, not a failure of the test.

"aborted: <reason>"
    The test stopped early to be safe: the machine got too hot (75 °C), the EC
    stopped answering, a write threw an error, or you cancelled. The fan was
    handed back to the BIOS.

Either way, when the program exits the fan is under BIOS control. If the report
says the hand-back was NOT confirmed, the fan is still safe: 0x80 is the
firmware's power-on default and the BIOS takes over the moment the process ends.

OPTIONS
-------
  --yes         skip the YES prompt (for scripted runs only)
  --both-fans   write the level to both fan legs. The E14 Gen 6 has one fan; try
                this only if a normal run says "not controllable".

TROUBLESHOOTING
---------------
"Could not open the EC transport"
    PawnIO is not installed or its service is not running, one of the .bin / .dll
    files is missing from the folder, or this is not a ThinkPad.

"This test must run elevated"
    You started it by double-clicking. Use "Run as administrator".

"TPFanControl ... is running"
    Close TPFanControl completely (check the notification area) and run again.

"Hottest sensor reads NN °C"
    The laptop is warm. Let it idle for ten minutes and run again.
