// ThinkFan.Core — EC register map and constants.
//
// Every constant here is derived from TPFanCtrl2 v2.3.3 (FanDjango/TPFanCtrl2,
// tag 2.3.3, file fancontrol/fanstuff.cpp and fancontrol/portio.cpp), the
// version the SPEC says is known to control this laptop's fan. The citation on
// each line gives file:line in that tag; docs/EC-NOTES.md explains why each one
// is trusted, and which ones are unverified for the E14 Gen 6 (21M7).

namespace ThinkFan.Core.Ec;

/// <summary>
/// ThinkPad embedded-controller register map (single fan, E14 Gen 6 class machines).
/// </summary>
public static class EcRegisters
{
    /// <summary>
    /// Fan control byte. Bit 7 (0x80) = BIOS/automatic control; otherwise the raw
    /// value is the fan level (0..7 usual, 0x40 = "extreme"/full speed).
    /// TPFC 2.3.3 fancontrol/fanstuff.cpp:23 -- <c>TP_ECOFFSET_FAN (char)0x2F // 1 byte (binary xyzz zzz)</c>
    /// </summary>
    public const byte FanControl = 0x2F;

    /// <summary>
    /// Fan selector for the shared 16-bit RPM word: 0x00 selects fan 1 (CPU),
    /// 0x01 selects fan 2 (secondary/GPU) on two-fan machines.
    /// TPFC 2.3.3 fancontrol/fanstuff.cpp:27-29 -- <c>TP_ECOFFSET_FAN_SWITCH (char)0x31</c>,
    /// <c>TP_ECVALUE_SELFAN1 0x0000</c>, <c>TP_ECVALUE_SELFAN2 0x0001</c>.
    /// </summary>
    public const byte FanSelect = 0x31;

    /// <summary>Fan 1 selector value for <see cref="FanSelect"/>. fanstuff.cpp:28.</summary>
    public const byte FanSelectFan1 = 0x00;

    /// <summary>Fan 2 selector value for <see cref="FanSelect"/>. fanstuff.cpp:29.</summary>
    public const byte FanSelectFan2 = 0x01;

    /// <summary>
    /// Low byte of the 16-bit fan RPM word.
    /// TPFC 2.3.3 fancontrol/fanstuff.cpp:24 -- <c>TP_ECOFFSET_FANSPEED (char)0x84 // 16 bit word, lo/hi byte</c>
    /// </summary>
    public const byte FanRpmLow = 0x84;

    /// <summary>High byte of the 16-bit fan RPM word. fanstuff.cpp:24 (<c>FanSpeedHi</c> read at 0x85, :669/:689).</summary>
    public const byte FanRpmHigh = 0x85;

    /// <summary>
    /// First of 8 main temperature sensors (0x78..0x7F).
    /// TPFC 2.3.3 fancontrol/fanstuff.cpp:25 -- <c>TP_ECOFFSET_TEMP0 (char)0x78 // 8 temp sensor bytes from here</c>
    /// </summary>
    public const byte Temp0 = 0x78;

    /// <summary>
    /// First of 4 extended temperature sensors (0xC0..0xC3).
    /// TPFC 2.3.3 fancontrol/fanstuff.cpp:26 -- <c>TP_ECOFFSET_TEMP1 (char)0xC0 // 4 temp sensor bytes from here</c>
    /// </summary>
    public const byte TempExtended0 = 0xC0;

    /// <summary>Number of main sensors (0x78..0x7F). fanstuff.cpp:704 (<c>for (i = 0; i &lt; 8; i++)</c>).</summary>
    public const int MainSensorCount = 8;

    /// <summary>Number of extended sensors (0xC0..0xC3). fanstuff.cpp:721 (<c>for (i = 0; i &lt; 4; i++)</c>).</summary>
    public const int ExtendedSensorCount = 4;

    /// <summary>
    /// Sensor value meaning "not present" / "no reading". fanstuff.cpp:59 (<c>Sensors[i] != 0x80</c>)
    /// and :155 (<c>if (temp != 0 &amp;&amp; temp &lt; 128)</c>).
    /// </summary>
    public const byte SensorAbsent = 0x80;

    /// <summary>
    /// Highest plausible RPM; a larger 16-bit value is treated as garbage and the
    /// previous sample is kept. fanstuff.cpp:130-131 (<c>if (fan1speed &gt; 0x1fff) fan1speed = lastfan1speed</c>).
    /// </summary>
    public const int MaxPlausibleRpm = 0x1FFF;

    /// <summary>
    /// Bit 7 of the control byte = BIOS controls the fan. fanstuff.cpp:100,113 (<c>if (fanctrl &amp; 0x80)</c>).
    /// </summary>
    public const byte FanControlBiosBit = 0x80;

    /// <summary>
    /// Mask TPFC uses when it prints/compares a level out of the control byte. fanstuff.cpp:108,118 (<c>fanctrl &amp; 0x3F</c>).
    /// </summary>
    public const byte FanControlLevelMask = 0x3F;

    /// <summary>
    /// Highest "normal" level TPFC documents in its sample curve. TPFanControl.ini:269-275
    /// (<c>Level=80 7 0 0</c>). Levels above 7 only exist as 0x40/0x80 specials.
    /// </summary>
    public const byte MaxNormalLevel = 7;
}

/// <summary>
/// ACPI EC interface constants and port layouts.
/// Derived from TPFC 2.3.3 fancontrol/portio.cpp:22-40.
/// </summary>
public static class AcpiEc
{
    /// <summary>ACPI EC status bit: output buffer full. portio.cpp:31.</summary>
    public const byte FlagOutputBufferFull = 0x01;

    /// <summary>ACPI EC status bit: input buffer full. portio.cpp:32.</summary>
    public const byte FlagInputBufferFull = 0x02;

    /// <summary>ACPI EC status bit: last write to data port was a command. portio.cpp:33.</summary>
    public const byte FlagCommand = 0x08;

    /// <summary>ACPI EC status bit: SCI event pending (mews-se 2.7.0 portio.cpp:78).</summary>
    public const byte FlagSciEvent = 0x20;

    /// <summary>ACPI EC "read" command, written to the control port. portio.cpp:36.</summary>
    public const byte CommandRead = 0x80;

    /// <summary>ACPI EC "write" command, written to the control port. portio.cpp:37.</summary>
    public const byte CommandWrite = 0x81;

    /// <summary>ACPI EC burst-enable command (unused: these ECs do not implement burst mode). portio.cpp:38.</summary>
    public const byte CommandBurstEnable = 0x82;

    /// <summary>ACPI EC burst-disable command. portio.cpp:39.</summary>
    public const byte CommandBurstDisable = 0x83;

    /// <summary>ACPI EC query command. portio.cpp:40.</summary>
    public const byte CommandQuery = 0x84;
}

/// <summary>
/// One EC port pair. TPFC 2.3.3 knows exactly two layouts (fancontrol/portio.cpp:22-28).
/// </summary>
/// <param name="ControlPort">Status/command port.</param>
/// <param name="DataPort">Data port.</param>
/// <param name="Name">Human readable name used in logs.</param>
public readonly record struct EcPortLayout(ushort ControlPort, ushort DataPort, string Name)
{
    /// <summary>
    /// "ACPI_EC_TYPE1": ThinkPad EC window at 0x1604/0x1600. This is the layout TPFC 2.3.3
    /// tries first (portio.cpp:71-75, <c>if (this-&gt;EC_CTRL == 0) { ... TYPE1 ... }</c>) and the
    /// one the SPEC measured as reachable through PawnIO's LpcThinkpadEC module.
    /// </summary>
    public static readonly EcPortLayout Type1ThinkPad = new(0x1604, 0x1600, "ACPI_EC_TYPE1");

    /// <summary>
    /// "ACPI_EC_TYPE2": classic ACPI EC ports 0x66/0x62, the pair the ECDT advertises and
    /// the fallback TPFC switches to when TYPE1 times out (portio.cpp:80-89).
    /// </summary>
    public static readonly EcPortLayout Type2Classic = new(0x66, 0x62, "ACPI_EC_TYPE2");

    /// <summary>Layouts in TPFC's preference order.</summary>
    public static readonly IReadOnlyList<EcPortLayout> All = new[] { Type1ThinkPad, Type2Classic };
}

/// <summary>
/// Names of the inter-process mutex that serialises EC access between every program
/// that talks to the ThinkPad EC (this app, Lenovo LITSSVC, other fan tools).
/// </summary>
public static class EcMutexNames
{
    /// <summary>
    /// Mutex this project acquires, per the project spec ("global mutex name Global\Access_EC").
    /// </summary>
    public const string AccessEc = @"Global\Access_EC";

    /// <summary>
    /// Mutex TPFanCtrl2 itself uses: <c>MUTEXSEM(int state = FALSE, const char* name = "Access_Thinkpad_EC")</c>
    /// (TPFC 2.3.3 fancontrol/winstuff.h:53), announced in TPFanControl.ini:23-27. Taking both is
    /// the safe choice when the legacy tool may also be running; see docs/EC-NOTES.md.
    /// </summary>
    public const string LegacyAccessThinkpadEc = "Access_Thinkpad_EC";

    /// <summary>Session-local fallback when creating a Global\ object is not permitted.</summary>
    public const string AccessEcLocal = "Access_EC";
}
