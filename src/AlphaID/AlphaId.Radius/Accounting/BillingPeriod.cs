using System.Globalization;

namespace AlphaId.Radius.Accounting;

/// <summary>
/// 计费周期（自然月）工具：把 UTC 时间换算到配置时区后取 <c>yyyyMM</c> 作为周期键。
/// </summary>
public static class BillingPeriod
{
    /// <summary>默认计费时区（中国大陆，不使用夏令时，IANA 标识）。</summary>
    public const string DefaultTimeZoneId = "Asia/Shanghai";

    /// <summary>
    /// 解析配置的时区标识；未配置或无法解析时回退到 <see cref="DefaultTimeZoneId"/>。
    /// </summary>
    public static TimeZoneInfo ResolveTimeZone(string? timeZoneId)
    {
        string id = string.IsNullOrWhiteSpace(timeZoneId) ? DefaultTimeZoneId : timeZoneId;
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(id);
        }
        catch (TimeZoneNotFoundException)
        {
            return TimeZoneInfo.FindSystemTimeZoneById(DefaultTimeZoneId);
        }
        catch (InvalidTimeZoneException)
        {
            return TimeZoneInfo.FindSystemTimeZoneById(DefaultTimeZoneId);
        }
    }

    /// <summary>
    /// 计算给定 UTC 时间所属计费周期的键（配置时区下的 <c>yyyyMM</c>）。
    /// </summary>
    public static string GetPeriodKey(DateTimeOffset utcTime, TimeZoneInfo timeZone)
    {
        DateTime local = TimeZoneInfo.ConvertTime(utcTime, timeZone).DateTime;
        return local.ToString("yyyyMM", CultureInfo.InvariantCulture);
    }
}
