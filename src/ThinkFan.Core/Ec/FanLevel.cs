namespace ThinkFan.Core.Ec;

/// <summary>
/// A fan level as written to EC register 0x2F.
/// </summary>
/// <remarks>
/// TPFC 2.3.3 writes the level byte verbatim (fancontrol/fanstuff.cpp:433-434
/// <c>WriteByteToEC(TP_ECOFFSET_FAN, fanctrl)</c>), so this type keeps the raw byte and only
/// adds meaning on top. Normal levels are 0..7 (TPFanControl.ini:269-275); 0x40 (64) is the
/// "extreme" level the ini warns may be unsupported/damaging (TPFanControl.ini:226-232);
/// 0x80 (128) means "give the fan back to the BIOS" (fanstuff.cpp:264-265, ini:228-232).
/// </remarks>
public readonly record struct FanLevel(byte Value) : IComparable<FanLevel>
{
    /// <summary>Fan stopped / lowest level. fanstuff.cpp:349-352 (level 0 is the "turn off" step).</summary>
    public static readonly FanLevel Off = new(0x00);

    /// <summary>Normal level 1.</summary>
    public static readonly FanLevel Level1 = new(0x01);

    /// <summary>Normal level 2.</summary>
    public static readonly FanLevel Level2 = new(0x02);

    /// <summary>Normal level 3.</summary>
    public static readonly FanLevel Level3 = new(0x03);

    /// <summary>Normal level 4.</summary>
    public static readonly FanLevel Level4 = new(0x04);

    /// <summary>Normal level 5.</summary>
    public static readonly FanLevel Level5 = new(0x05);

    /// <summary>Normal level 6.</summary>
    public static readonly FanLevel Level6 = new(0x06);

    /// <summary>Highest normal level (7).</summary>
    public static readonly FanLevel Level7 = new(0x07);

    /// <summary>
    /// 0x40: TPFC calls this "extreme" and warns it may be an unsupported and even damaging
    /// mode (TPFanControl.ini:226-232). Some ECs use it as full-speed/disengaged.
    /// </summary>
    public static readonly FanLevel FullSpeed = new(0x40);

    /// <summary>
    /// 0x80: hand control back to the BIOS (automatic curve). TPFC writes it on BIOS mode,
    /// on exit and on lid close (fanstuff.cpp:264-265, :1332, :1366).
    /// </summary>
    public static readonly FanLevel BiosAuto = new(0x80);

    /// <summary>Raw byte as written to the EC.</summary>
    public byte Raw => Value;

    /// <summary>True when the BIOS owns the fan (bit 7 set). fanstuff.cpp:100.</summary>
    public bool IsBiosAuto => (Value & EcRegisters.FanControlBiosBit) != 0;

    /// <summary>True for a plain 0..7 level.</summary>
    public bool IsNormal => Value <= EcRegisters.MaxNormalLevel;

    /// <summary>True for 0x40, the "extreme"/full-speed special level.</summary>
    public bool IsFullSpeed => Value == FanLevel.FullSpeed.Value;

    /// <summary>
    /// 0..7 for a normal level, otherwise 7 (so ordering/stepping never treats a special
    /// level as quieter than level 7).
    /// </summary>
    public int Index => Value <= EcRegisters.MaxNormalLevel ? Value : EcRegisters.MaxNormalLevel;

    /// <summary>Creates a level from the raw EC byte.</summary>
    public static FanLevel FromRaw(byte value) => new(value);

    /// <summary>Creates a normal level (0..7), clamping out-of-range input.</summary>
    public static FanLevel FromIndex(int index) => new((byte)Math.Clamp(index, 0, EcRegisters.MaxNormalLevel));

    /// <summary>
    /// Parses a level the way TPFanControl.ini writes it: 0..7 normal, 64 = 0x40,
    /// 128 = BIOS. Any other 0..255 byte is preserved as-is.
    /// </summary>
    public static FanLevel Parse(int value)
    {
        if (value is < 0 or > 255)
            throw new ArgumentOutOfRangeException(nameof(value), value, "Fan level must fit in one byte.");
        return new FanLevel((byte)value);
    }

    /// <summary>Orders levels by <see cref="Index"/>, then by raw value (so 0x40 &gt; 7 and 0x80 ranks highest).</summary>
    public int CompareTo(FanLevel other)
    {
        var rank = Rank().CompareTo(other.Rank());
        return rank != 0 ? rank : Value.CompareTo(other.Value);
    }

    private int Rank() => IsBiosAuto ? 1000 : IsFullSpeed ? 100 : Index;

    /// <inheritdoc />
    public override string ToString() => Value switch
    {
        0x80 => "BIOS",
        0x40 => "FullSpeed",
        <= EcRegisters.MaxNormalLevel => $"Level{Value}",
        _ => $"0x{Value:X2}"
    };

    /// <summary>True when <paramref name="left"/> ranks hotter/stronger than <paramref name="right"/>.</summary>
    public static bool operator >(FanLevel left, FanLevel right) => left.CompareTo(right) > 0;

    /// <summary>True when <paramref name="left"/> ranks cooler/weaker than <paramref name="right"/>.</summary>
    public static bool operator <(FanLevel left, FanLevel right) => left.CompareTo(right) < 0;

    /// <summary>True when <paramref name="left"/> ranks at least as hot as <paramref name="right"/>.</summary>
    public static bool operator >=(FanLevel left, FanLevel right) => left.CompareTo(right) >= 0;

    /// <summary>True when <paramref name="left"/> ranks at most as hot as <paramref name="right"/>.</summary>
    public static bool operator <=(FanLevel left, FanLevel right) => left.CompareTo(right) <= 0;
}
