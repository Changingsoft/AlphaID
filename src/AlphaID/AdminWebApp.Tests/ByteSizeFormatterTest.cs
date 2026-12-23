using AdminWebApp;

namespace AdminWebApp.Tests;

/// <summary>
/// 验证 <see cref="ByteSizeFormatter"/>：按 1024 进制在 B / kB / MB / GB / TB 间自适应选择单位，
/// 最多两位小数并去掉末尾 0，四舍五入进位避免出现 1024 kB。
/// </summary>
public class ByteSizeFormatterTest
{
    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(-5, "0 B")]
    [InlineData(1, "1 B")]
    [InlineData(1023, "1023 B")]
    [InlineData(1024, "1 kB")]
    [InlineData(1536, "1.5 kB")]
    [InlineData(1310720, "1.25 MB")]
    [InlineData(1048576, "1 MB")]
    [InlineData(1572864, "1.5 MB")]
    [InlineData(1048575, "1 MB")]
    [InlineData(1073741824, "1 GB")]
    [InlineData(1610612736, "1.5 GB")]
    [InlineData(1099511627776, "1 TB")]
    public void Format_SelectsAdaptiveUnit(long bytes, string expected)
    {
        Assert.Equal(expected, ByteSizeFormatter.Format(bytes));
    }

    [Fact]
    public void Format_Nullable_ReturnsDashForNull()
    {
        Assert.Equal("-", ByteSizeFormatter.Format((long?)null));
        Assert.Equal("1 kB", ByteSizeFormatter.Format(1024L));
    }
}
