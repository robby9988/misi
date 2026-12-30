using Misi.Native.Core.Experience;
using Xunit;

namespace Misi.Native.Tests.Experience;

public sealed class NativeDesignSystemTests
{
    [Fact]
    public void LightAndDarkPalettesMeetWcagAaContrastForBodyAndMutedText()
    {
        foreach (var palette in new[] { NativeThemePalette.Light, NativeThemePalette.Dark })
        {
            Assert.True(NativeThemePalette.ContrastRatio(palette.Ink, palette.Surface) >= 7.0);
            Assert.True(NativeThemePalette.ContrastRatio(palette.Ink, palette.Card) >= 7.0);
            Assert.True(NativeThemePalette.ContrastRatio(palette.Secondary, palette.Surface) >= 7.0);
            Assert.True(NativeThemePalette.ContrastRatio(palette.Secondary, palette.Tray) >= 7.0);
            Assert.True(NativeThemePalette.ContrastRatio(palette.Muted, palette.Surface) >= 4.5);
            Assert.True(NativeThemePalette.ContrastRatio(palette.Muted, palette.Tray) >= 4.5);
            Assert.True(NativeThemePalette.ContrastRatio(palette.Muted, palette.Card) >= 4.5);
            Assert.True(NativeThemePalette.ContrastRatio(0xFFFFFFu, palette.PrimaryAction) >= 4.5);
        }
        Assert.True(NativeThemePalette.ContrastRatio(0xFFFFFFu, NativeThemePalette.Light.Danger) >= 4.5);
    }

    [Fact]
    public void MechaDarkDecouplesFocusAndConstructiveActionsFromDangerCrimson()
    {
        var dark = NativeThemePalette.Dark;
        Assert.NotEqual(dark.Danger, dark.FocusVisual);
        Assert.NotEqual(dark.Danger, dark.PrimaryAction);
        Assert.NotEqual(dark.Danger, dark.Positive);
        Assert.Equal(0x8FBBE8u, dark.FocusVisual);
        Assert.Equal(0xE53935u, dark.Danger);
        Assert.Equal(0x2D775Eu, dark.PrimaryAction);
    }

    [Theory]
    [InlineData("¥312.40", "¥", "312", ".40")]
    [InlineData("78.4%", "", "78", ".4%")]
    [InlineData("7 / 12 轮", "", "7", " / 12 轮")]
    [InlineData("17:30", "", "17:30", "")]
    [InlineData("12,480", "", "12,480", "")]
    [InlineData("暂无数据", "", "暂无数据", "")]
    [InlineData("", "", "", "")]
    public void OpticalNumeralSplitsPrefixesCoresAndSuffixes(string input, string prefix, string core, string suffix)
    {
        var parts = OpticalNumeralParts.Split(input);
        Assert.Equal(prefix, parts.Prefix);
        Assert.Equal(core, parts.Core);
        Assert.Equal(suffix, parts.Suffix);
    }

    [Theory]
    [InlineData("17:30", 1, "18:30")]
    [InlineData("23:15", 1, "00:15")]
    [InlineData("00:45", -1, "23:45")]
    [InlineData("09:00:30", -2, "07:00:30")]
    [InlineData("invalid", 1, "10:00")]
    public void ClockTimeStepperStepsHoursAcrossMidnight(string input, int delta, string expected)
    {
        Assert.Equal(expected, ClockTimeStepper.StepHours(input, delta));
    }

    [Theory]
    [InlineData("17:30", 5, "17:35")]
    [InlineData("17:55", 5, "18:00")]
    [InlineData("23:55", 10, "00:05")]
    [InlineData("00:00", -5, "23:55")]
    [InlineData("09:00:15", 5, "09:05:15")]
    [InlineData("", -5, "08:55")]
    public void ClockTimeStepperStepsMinutesAcrossHoursAndMidnight(string input, int delta, string expected)
    {
        Assert.Equal(expected, ClockTimeStepper.StepMinutes(input, delta));
    }
}
