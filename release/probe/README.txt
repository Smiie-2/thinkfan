ThinkFan Hardware Discovery & Compatibility Probe (v0.4.1)
===========================================================

Use this portable tool on any Windows x64 ThinkPad to collect the hardware data
needed to add support for your model in ThinkFan.

How to run
----------
1. Extract the entire ZIP to a folder on your ThinkPad.
2. Close any other fan utilities (TPFanControl, FanControl, NBFC).
3. Double-click Run-Probe.cmd.
   - It requests Administrator privileges so it can read the Embedded Controller.
   - If PawnIO is not installed yet, it asks before installing the bundled
     official signed PawnIO driver (or you can decline for a WMI-only report).
   - It runs a strictly read-only EC probe first (Type 1 + Type 2 layouts,
     all 12 TPFC sensor slots, 0x2F, 0x31, and fan RPM).
   - After a clean read-only pass, it displays a safety disclaimer and lets
     you optionally type YES to test guarded fan levels 2 and 5 (never 0 or
     0x40), then restores BIOS auto control (0x80).

Privacy
-------
Generated reports (.md, .json, .zip) exclude serial numbers, SMBIOS UUIDs,
computer hostnames, Windows usernames, MAC addresses, and user-profile paths.

Submitting your report
----------------------
Open an issue on GitHub (https://github.com/Smiie-2/thinkfan/issues):
- Paste the contents of the generated .md file, and/or
- Attach the generated .zip file from the reports\ folder.

Uninstalling PawnIO (optional)
------------------------------
If you installed PawnIO just for this probe and want to remove it later,
uninstall "PawnIO" from Windows Settings -> Apps -> Installed apps.
