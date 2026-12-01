using System.Text.RegularExpressions;

namespace AlphaId.Radius.Authentication;

/// <summary>
/// MAB（MAC Authentication Bypass）认证主体，用于网络打印机等无用户登录设备按 MAC 地址接入。
/// </summary>
/// <remarks>
/// MAB 场景下，RADIUS 请求的用户名与密码通常形如 MAC 地址（如 <c>aabbccddeeff</c>），
/// 或由 Calling-Station-Id 提供设备 MAC。认证时查询设备凭据表判断是否放行。
/// </remarks>
public sealed partial class MacAuthenticator(IMacAuthenticator macAuthenticator) : IRadiusAuthenticator
{
    public bool CanHandle(RadiusAuthenticationContext context)
    {
        // MAB 的判定：无密码，且用户名或 Calling-Station-Id 形如 MAC 地址。
        if (context.Password != null)
            return false;

        string? candidate = context.UserName ?? context.CallingStationId;
        return candidate != null && MacRegex().IsMatch(candidate);
    }

    public async Task<RadiusAuthenticationResult> AuthenticateAsync(RadiusAuthenticationContext context, CancellationToken cancellationToken = default)
    {
        string? candidate = context.UserName ?? context.CallingStationId;
        string mac = NormalizeMac(candidate!);

        bool allowed = await macAuthenticator.IsAllowedAsync(mac, cancellationToken);
        return allowed
            ? RadiusAuthenticationResult.Success()
            : RadiusAuthenticationResult.Fail("设备未被授权接入");
    }

    /// <summary>
    /// 归一化 MAC 地址，去除分隔符并转为小写（如 <c>AA:BB:CC:DD:EE:FF</c> → <c>aabbccddeeff</c>）。
    /// </summary>
    public static string NormalizeMac(string mac)
    {
        return mac.Replace(":", "").Replace("-", "").Replace(".", "").ToLowerInvariant();
    }

    [GeneratedRegex(@"^[0-9A-Fa-f]{2}([:-]?)[0-9A-Fa-f]{2}(\1[0-9A-Fa-f]{2}){4}$")]
    private static partial Regex MacRegex();
}
