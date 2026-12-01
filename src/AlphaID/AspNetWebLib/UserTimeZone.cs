using System.Security.Claims;

namespace AspNetWebLib;

/// <summary>
/// 用户时区辅助。从当前用户主体中的 <c>zoneinfo</c> 声明读取用户所选时区（IANA 名称），
/// 并据此将日期时间转换为用户本地时间进行显示。
/// </summary>
public static class UserTimeZone
{
    /// <summary>
    /// 承载用户时区的声明类型。与 Duende.IdentityModel 的 <c>JwtClaimTypes.ZoneInfo</c> 一致。
    /// </summary>
    public const string ZoneInfoClaimType = "zoneinfo";

    /// <summary>
    /// 获取指定用户主体所选时区。按以下顺序解析：
    /// <list type="number">
    /// <item>用户主体中的 <c>zoneinfo</c> 声明；</item>
    /// <item>配置的默认时区（若调用方提供）；</item>
    /// <item>服务器本地时区。</item>
    /// </list>
    /// </summary>
    /// <param name="principal">当前用户主体，可为空。</param>
    /// <param name="defaultTimeZone">未设置时区时回退的默认时区（IANA 名称），可为空。</param>
    /// <returns>解析出的时区。无法识别时返回服务器本地时区。</returns>
    public static TimeZoneInfo GetUserTimeZone(ClaimsPrincipal? principal, string? defaultTimeZone = null)
    {
        string? ianaId = principal?.FindFirstValue(ZoneInfoClaimType);
        if (string.IsNullOrWhiteSpace(ianaId))
            ianaId = defaultTimeZone;

        if (!string.IsNullOrWhiteSpace(ianaId))
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(ianaId);
            }
            catch (TimeZoneNotFoundException)
            {
                // 时区 ID 无效时回退。
            }
            catch (InvalidTimeZoneException)
            {
                // 时区数据损坏时回退。
            }
        }

        return TimeZoneInfo.Local;
    }

    /// <summary>
    /// 使用用户时区将 <see cref="DateTimeOffset"/> 转换为用户本地时间（保留原始偏移以外的本地表示）。
    /// </summary>
    public static DateTimeOffset ToUserLocal(this DateTimeOffset value, ClaimsPrincipal? principal, string? defaultTimeZone = null)
    {
        TimeZoneInfo tz = GetUserTimeZone(principal, defaultTimeZone);
        return TimeZoneInfo.ConvertTime(value, tz);
    }

    /// <summary>
    /// 使用用户时区将 <see cref="DateTimeOffset?"/> 转换为用户本地时间。
    /// </summary>
    public static DateTimeOffset? ToUserLocal(this DateTimeOffset? value, ClaimsPrincipal? principal, string? defaultTimeZone = null)
    {
        return value?.ToUserLocal(principal, defaultTimeZone);
    }

    /// <summary>
    /// 使用用户时区将 <see cref="DateTime"/> 转换为用户本地时间。
    /// </summary>
    /// <remarks>
    /// 未指定 <see cref="DateTime.Kind"/> 的值按未指定（<see cref="DateTimeKind.Unspecified"/>）处理，
    /// 将直接视为该时区的本地时间，不做偏移调整。
    /// </remarks>
    public static DateTime ToUserLocal(this DateTime value, ClaimsPrincipal? principal, string? defaultTimeZone = null)
    {
        TimeZoneInfo tz = GetUserTimeZone(principal, defaultTimeZone);
        return value.Kind switch
        {
            DateTimeKind.Utc => TimeZoneInfo.ConvertTimeFromUtc(value, tz),
            DateTimeKind.Local => TimeZoneInfo.ConvertTime(value, tz),
            _ => value
        };
    }

    /// <summary>
    /// 使用用户时区将 <see cref="DateTime?"/> 转换为用户本地时间。
    /// </summary>
    public static DateTime? ToUserLocal(this DateTime? value, ClaimsPrincipal? principal, string? defaultTimeZone = null)
    {
        return value?.ToUserLocal(principal, defaultTimeZone);
    }
}
