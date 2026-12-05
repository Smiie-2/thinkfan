using ThinkFan.Service;
using Xunit;

namespace ThinkFan.Service.Tests;

public sealed class TargetIdentityTests
{
    [Theory]
    [InlineData("21M7CTO1WW", "R2JET48W(1.25 )")]
    [InlineData("21M7CTO1WW", "R2JET48W(1.25)")]
    [InlineData("21M7CTO1WW", "R2JET48W (1.25 )")]
    [InlineData(" 21m7cto1ww ", " r2jet48w ( 1.25 ) ")]
    public void Accepts_supported_model_and_normalized_bios_variants(string model, string bios)
    {
        TargetIdentity.RequireMatch(model, bios);
    }

    [Theory]
    [InlineData("21M7CTO1WW", "R2JET47W(1.24 )")]
    [InlineData("21KC0000US", "R2JET48W(1.25 )")]
    [InlineData(null, null)]
    public void Rejects_unsupported_model_or_bios(string? model, string? bios)
    {
        Assert.Throws<InvalidOperationException>(() => TargetIdentity.RequireMatch(model, bios));
    }

    [Theory]
    [InlineData("thinkfan", true)]
    [InlineData("zcfan", true)]
    [InlineData("nbfc_service", true)]
    [InlineData("ThinkFan.Service", false)]
    [InlineData("ThinkFan.App", false)]
    public void Distinguishes_competing_linux_fan_daemons_from_thinkfan(string processName, bool expectedConflict)
    {
        Assert.Equal(expectedConflict, TargetIdentity.IsLinuxFanTool(processName));
    }
}
