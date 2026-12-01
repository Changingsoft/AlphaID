using System.Security.Claims;

namespace AspNetWebLib;

/// <summary>
/// 用户时区辅助。从当前用户主体中的 <c>zoneinfo</c> 声明读取用户所选时区（IANA 名称），
/// 并据此将日期时间转换为用户本地时间进行显示。
/// </summary>
public static class UserTimeZone
{
    /// <summary>
    /// 表示一个可供用户选择的时区选项。
    /// </summary>
    /// <param name="Id">IANA 时区标识符（如 <c>Asia/Shanghai</c>）。</param>
    /// <param name="DisplayName">面向用户的显示名称。</param>
    public record TimeZoneOption(string Id, string DisplayName);

    /// <summary>
    /// 获取可供用户选择的时区选项列表。值统一为 IANA 时区标识符，
    /// 显示名称包含本地化时区名称与 UTC 偏移，跨平台（Windows/Linux）value 一致。
    /// </summary>
    public static IReadOnlyList<TimeZoneOption> GetTimeZoneOptions()
    {
        var options = new List<TimeZoneOption>();
        foreach (TimeZoneInfo tz in TimeZoneInfo.GetSystemTimeZones())
        {
            // 统一转换为 IANA 名称，保证 Windows 与 Linux 上 value 一致。
            string ianaId = tz.Id;
            if (OperatingSystem.IsWindows() && tz.Id is not "UTC")
            {
                if (TimeZoneInfo.TryConvertWindowsIdToIanaId(tz.Id, out string? iana))
                    ianaId = iana;
            }

            options.Add(new TimeZoneOption(ianaId, FormatDisplayName(tz)));
        }

        return options
            .OrderBy(o => GetUtcOffset(o.Id))
            .ThenBy(o => o.DisplayName, StringComparer.Ordinal)
            .ToList();
    }

    private static string FormatDisplayName(TimeZoneInfo tz)
    {
        string offset = tz.BaseUtcOffset == TimeSpan.Zero
            ? "UTC±00:00"
            : $"UTC{(tz.BaseUtcOffset < TimeSpan.Zero ? "-" : "+")}{tz.BaseUtcOffset:hh\\:mm}";
        // DisplayName 是操作系统提供的本地化时区名称（跟随系统语言）。
        // Windows 的 DisplayName 已自带 “(UTC+08:00)” 偏移前缀，直接使用即可；
        // 部分平台（如 Linux 的 tzdata）只给出名称，此时补充 UTC 偏移。
        return tz.DisplayName.Contains("(UTC", StringComparison.Ordinal)
            ? tz.DisplayName
            : $"{tz.DisplayName} ({offset})";
    }

    private static TimeSpan GetUtcOffset(string ianaId)
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(ianaId).BaseUtcOffset;
        }
        catch (Exception)
        {
            return TimeSpan.Zero;
        }
    }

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
