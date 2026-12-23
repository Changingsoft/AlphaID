using System.Globalization;

namespace AdminWebApp;

/// <summary>
/// 时长单位。
/// </summary>
public enum DurationUnit
{
    /// <summary>天。</summary>
    Day,

    /// <summary>小时。</summary>
    Hour,

    /// <summary>分钟。</summary>
    Minute,

    /// <summary>秒。</summary>
    Second,
}

/// <summary>
/// 时长格式化：把秒数自适应拆分为天 / 小时 / 分钟 / 秒，最多显示两个相邻单位（去掉为 0 的较低单位）。
/// </summary>
/// <remarks>
/// <para>
/// 例：<c>0</c> → <c>0 秒</c>；<c>45</c> → <c>45 秒</c>；<c>90</c> → <c>1 分 30 秒</c>；
/// <c>3600</c> → <c>1 小时</c>；<c>3661</c> → <c>1 小时 1 分</c>；<c>90061</c> → <c>1 天 1 小时</c>。
/// </para>
/// <para>
/// 只展示最高两位：超过一天时不再显示分钟与秒，超过一小时时不再显示秒，避免表格里出现冗长文本；
/// 精确秒数通过显示模板的 <c>title</c> 提示。
/// </para>
/// </remarks>
public static class DurationFormatter
{
    /// <summary>
    /// 把秒数拆分为需要显示的单位与数值（最多两个相邻单位，按从大到小排列）。
    /// </summary>
    /// <param name="totalSeconds">总秒数；≤0 返回单个 0 秒。</param>
    public static IReadOnlyList<(long Value, DurationUnit Unit)> Decompose(long totalSeconds)
    {
        if (totalSeconds <= 0)
            return [(0, DurationUnit.Second)];

        long days = totalSeconds / 86400;
        long hours = totalSeconds % 86400 / 3600;
        long minutes = totalSeconds % 3600 / 60;
        long seconds = totalSeconds % 60;

        if (days > 0)
            return hours > 0 ? [(days, DurationUnit.Day), (hours, DurationUnit.Hour)] : [(days, DurationUnit.Day)];

        if (hours > 0)
            return minutes > 0 ? [(hours, DurationUnit.Hour), (minutes, DurationUnit.Minute)] : [(hours, DurationUnit.Hour)];

        if (minutes > 0)
            return seconds > 0 ? [(minutes, DurationUnit.Minute), (seconds, DurationUnit.Second)] : [(minutes, DurationUnit.Minute)];

        return [(seconds, DurationUnit.Second)];
    }

    /// <summary>
    /// 格式化时长。
    /// </summary>
    /// <param name="totalSeconds">总秒数；≤0 按 0 秒处理。</param>
    /// <param name="unitLabel">单位名称解析函数（用于本地化，如 <c>Day</c> → <c>天</c> / <c>d</c>）。</param>
    public static string Format(long totalSeconds, Func<DurationUnit, string> unitLabel)
    {
        ArgumentNullException.ThrowIfNull(unitLabel);

        IEnumerable<string> parts = Decompose(totalSeconds)
            .Select(part => string.Create(CultureInfo.InvariantCulture, $"{part.Value} {unitLabel(part.Unit)}"));
        return string.Join(" ", parts);
    }

    /// <summary>
    /// 格式化可空时长；<c>null</c> 返回 <c>-</c>。
    /// </summary>
    public static string Format(long? totalSeconds, Func<DurationUnit, string> unitLabel)
        => totalSeconds.HasValue ? Format(totalSeconds.Value, unitLabel) : "-";
}
