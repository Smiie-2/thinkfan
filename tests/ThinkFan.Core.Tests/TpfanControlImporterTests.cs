using ThinkFan.Core.Ec;
using ThinkFan.Core.Import;
using ThinkFan.Core.Profiles;
using Xunit;

namespace ThinkFan.Core.Tests;

/// <summary>
/// TPFanControl.ini importer tests. The fixture is TPFanCtrl2 2.3.3's own shipped
/// <c>fancontrol/TPFanControl.ini</c> (reproduced verbatim below, trimmed to the settings this app
/// understands plus the comments that define their meaning).
/// </summary>
public class TpfanControlImporterTests
{
    /// <summary>Verbatim excerpt of fancontrol/TPFanControl.ini from tag 2.3.3, lines 35-300.</summary>
    private const string ShippedIni = """
// "Active=0" program just reads config.
// "Active=1" allow program to modify fan.
// "Active=2" program will come up in smart mode.
// "Active=3" program will come up in manual mode.
Active=2
// -----------------------------------------------------------------
ManFanSpeed=0
ManModeExit=78 //ManModeExit=172 // with Fahrenheit
StayOnTop=1
SlimDialog=0
BluetoothEDR=0
ProcessPriority=2
NoBallons=1
Cycle=5
NoExtSensor=0
StartMinimized=1
IconCycle=1
ShowTempIcon=1
IconLevels=65 75 80 // Fahrenheit: IconLevels=122 140 158
FanBeep=0 0
MaxReadErrors= 10
Log2File=0
Log2csv=0
IgnoreSensors=no5
SensorName5=no5
//SensorName6=x7d
ShowBiasedTemps=1
ShowAll=0
MenuLabelSM1=Smart Mode 1/ Label for Icon Menu, must be terminated by '/'
// Level=60 0 0 0 // Level=140 0 0 0
// Level=65 1 0 0 // Level=150 1 0 0
// Level=75 3 0 0 // Level=165 3 0 0
Level=50 0 0 0 // Level2=70 0 0 0
Level=60 1 0 0 // Level2=90 1 0 0
Level=70 2 0 0 // Level2=100 2 0 0
Level=80 4 0 0 // Level2=110 3 0 0
Level=90 7 0 0 // Level2=130 7 0 0
IconColorFan=1
Lev64Norm=1
""";

    [Fact]
    public void Parses_the_shipped_curve()
    {
        var config = TpfanControlImporter.Parse(ShippedIni);

        Assert.Equal(new[] { 50, 60, 70, 80, 90 }, config.Levels.Select(l => l.Temp));
        Assert.Equal(new[] { 0, 1, 2, 4, 7 }, config.Levels.Select(l => l.Fan));
        Assert.All(config.Levels, level => Assert.Equal(0, level.HystUp));
        Assert.All(config.Levels, level => Assert.Equal(0, level.HystDown));
    }

    [Fact]
    public void Trailing_comments_are_stripped_not_parsed_as_levels()
    {
        var config = TpfanControlImporter.Parse(ShippedIni);

        // Every shipped Level= line carries a "// Level2=..." alternative that must be ignored.
        Assert.Equal(5, config.Levels.Count);
        Assert.Empty(config.Levels2);
    }

    [Fact]
    public void Commented_out_settings_are_skipped()
    {
        var config = TpfanControlImporter.Parse(ShippedIni);

        // SensorName6 and the four alternative Level= lines are commented out.
        Assert.DoesNotContain(6, config.SensorNames.Keys);
        Assert.Equal("no5", config.SensorNames[5]);
    }

    [Fact]
    public void Scalar_settings_are_read()
    {
        var config = TpfanControlImporter.Parse(ShippedIni);

        Assert.Equal(2, config.Active);
        Assert.Equal(0, config.ManFanSpeed);
        Assert.Equal(78, config.ManModeExit);
        Assert.Equal(5, config.Cycle);
        Assert.Equal(10, config.MaxReadErrors);
        Assert.True(config.Lev64Norm);
        Assert.False(config.NoExtSensor);
        Assert.Equal(new[] { "no5" }, config.IgnoreSensors);
        Assert.Equal(new[] { 65, 75, 80 }, config.IconLevels);
        Assert.Equal("Smart Mode 1", config.MenuLabelSM1);
        Assert.False(config.IsFahrenheit);
    }

    [Fact]
    public void Key_matching_is_case_insensitive_like_tpfc()
    {
        // TPFC compares with _strnicmp (fancontrol/misc.cpp:144), so Level= and LEVEL= are the same key.
        var config = TpfanControlImporter.Parse("LEVEL=55 2 1 3\nmaxreaderrors=4\n");

        Assert.Single(config.Levels);
        Assert.Equal((55, 2, 1, 3), config.Levels[0]);
        Assert.Equal(4, config.MaxReadErrors);
    }

    [Fact]
    public void Hysteresis_columns_are_parsed()
    {
        var config = TpfanControlImporter.Parse("Level=60 0 0 5\nLevel=75 3 2 0\n");

        Assert.Equal(5, config.Levels[0].HystDown);
        Assert.Equal(0, config.Levels[0].HystUp);
        Assert.Equal(2, config.Levels[1].HystUp);
    }

    [Fact]
    public void Missing_hysteresis_columns_default_to_zero()
    {
        var config = TpfanControlImporter.Parse("Level=50 0\nLevel=70 3 2\n");

        Assert.Equal((50, 0, 0, 0), config.Levels[0]);
        Assert.Equal((70, 3, 2, 0), config.Levels[1]);
    }

    [Fact]
    public void Fahrenheit_files_are_detected_and_converted()
    {
        // TPFanControl.ini:14 and misc.cpp:536: a first level at 80+ means the file is Fahrenheit.
        var ini = "Level=122 0 0 0\nLevel=140 1 0 0\nLevel=176 4 0 0\nLevel=194 7 0 0\n";
        var config = TpfanControlImporter.Parse(ini);

        Assert.True(config.IsFahrenheit);

        var profile = config.ToProfile();

        Assert.Equal(new[] { 50.0, 60, 80, 90 }, profile.Points.Select(p => p.TemperatureC));
        Assert.Equal(new[] { FanLevel.Off, FanLevel.Level1, FanLevel.Level4, FanLevel.Level7 },
            profile.Points.Select(p => p.Level));
    }

    [Fact]
    public void Converted_profile_is_usable_and_named_from_the_menu_label()
    {
        var config = TpfanControlImporter.Parse(ShippedIni);
        var profile = config.ToProfile();

        profile.Validate();

        Assert.Equal("Smart Mode 1", profile.DisplayName);
        Assert.False(profile.IsBuiltIn);
        Assert.Equal(FanLevel.Off, profile.Floor);
        Assert.Equal(FanLevel.Level7, profile.Ceiling);
    }

    [Fact]
    public void Level_128_in_a_curve_is_rejected_with_an_explanation()
    {
        // Fan speed 128 means "hand to the BIOS" (TPFanControl.ini:228-232); a curve step cannot
        // express that, so the importer must say so instead of silently writing 0x80 mid-curve.
        var config = TpfanControlImporter.Parse("Level=50 0 0 0\nLevel=95 128 0 0\n");

        var ex = Assert.Throws<Curves.CurveValidationException>(() => config.ToProfile());
        Assert.Contains("128", ex.Message);
    }

    [Fact]
    public void Empty_file_yields_no_curve_and_no_crash()
    {
        var config = TpfanControlImporter.Parse("");

        Assert.False(config.HasCurve);
        Assert.Throws<Curves.CurveValidationException>(() => config.ToProfile());
    }

    [Fact]
    public void Unknown_keys_are_collected_not_fatal()
    {
        var config = TpfanControlImporter.Parse("SomethingNew=1\nActive=1\n");

        Assert.Equal(1, config.Active);
        Assert.Contains("SomethingNew", config.UnknownKeys);
    }

    [Fact]
    public void Legacy_ui_keys_are_understood_and_ignored()
    {
        var config = TpfanControlImporter.Parse(ShippedIni);

        Assert.Empty(config.UnknownKeys);
    }

    [Fact]
    public void Windows_line_endings_and_blank_lines_are_handled()
    {
        var config = TpfanControlImporter.Parse("Active=3\r\n\r\nLevel=55 1 0 0\r\nLevel=75 4 0 0\r\n");

        Assert.Equal(3, config.Active);
        Assert.Equal(2, config.Levels.Count);
        Assert.Equal((55, 1, 0, 0), config.Levels[0]);
    }

    [Fact]
    public void Importer_and_curve_engine_agree_on_the_shipped_curve()
    {
        var config = TpfanControlImporter.Parse(ShippedIni);
        var engine = new Curves.CurveEngine(config.ToProfile().ToCurve());

        // Same breakpoints TPFC documents in its ini comments. Each evaluation is seconds apart
        // because the engine refuses to change levels faster than its minimum interval and ramps
        // by at most two levels per evaluation.
        Assert.Equal(FanLevel.Off, engine.Evaluate(45, TimeSpan.Zero).Level);
        Assert.Equal(FanLevel.Level1, engine.Evaluate(65, TimeSpan.FromSeconds(5)).Level);
        Assert.Equal(FanLevel.Level3, engine.Evaluate(85, TimeSpan.FromSeconds(10)).Level);
        Assert.Equal(FanLevel.Level4, engine.Evaluate(85, TimeSpan.FromSeconds(15)).Level);
    }
}
