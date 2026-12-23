using AdminWebApp;

namespace AdminWebApp.Tests;

/// <summary>
/// 验证 <see cref="DurationFormatter"/>：把秒数自适应拆分为天 / 小时 / 分钟 / 秒，最多显示两个相邻单位。
/// </summary>
public class DurationFormatterTest
{
    private static string Format(long seconds)
        => DurationFormatter.Format(seconds, unit => unit switch
        {
            DurationUnit.Day => "d",
            DurationUnit.Hour => "h",
            DurationUnit.Minute => "min",
            _ => "s",
        });

    [Theory]
    [InlineData(0, "0 s")]
    [InlineData(-5, "0 s")]
    [InlineData(1, "1 s")]
    [InlineData(59, "59 s")]
    [InlineData(60, "1 min")]
    [InlineData(61, "1 min 1 s")]
    [InlineData(90, "1 min 30 s")]
    [InlineData(3599, "59 min 59 s")]
    [InlineData(3600, "1 h")]
    [InlineData(3661, "1 h 1 min")]
    [InlineData(86399, "23 h 59 min")]
    [InlineData(86400, "1 d")]
    [InlineData(90061, "1 d 1 h")]
    [InlineData(172799, "1 d 23 h")]
    [InlineData(172800, "2 d")]
    public void Format_SelectsAdaptiveUnits(long seconds, string expected)
    {
        Assert.Equal(expected, Format(seconds));
    }

    [Fact]
    public void Format_Nullable_ReturnsDashForNull()
    {
        Assert.Equal("-", DurationFormatter.Format((long?)null, unit => unit.ToString()));
        Assert.Equal("1 h", Format(3600));
    }

    [Fact]
    public void Format_SupportsLocalizedUnitLabels()
    {
        static string Label(DurationUnit unit) => unit switch
        {
            DurationUnit.Day => "天",
            DurationUnit.Hour => "小时",
            DurationUnit.Minute => "分",
            _ => "秒",
        };

        Assert.Equal("1 天 1 小时", DurationFormatter.Format(90061, Label));
        Assert.Equal("1 小时 1 分", DurationFormatter.Format(3661, Label));
        Assert.Equal("45 秒", DurationFormatter.Format(45, Label));
    }
}
