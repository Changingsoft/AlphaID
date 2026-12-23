using System.Text.RegularExpressions;

namespace AlphaId.Radius.Authentication;

/// <summary>
/// MAB（MAC Authentication Bypass）认证主体，用于网络打印机等无用户登录设备按 MAC 地址接入。
/// </summary>
/// <remarks>
/// <para>
/// MAB 在不同 NAS 上的报文形态并不统一，本类接受两种：
/// </para>
/// <list type="number">
/// <item>只有身份、没有密码 —— 用户名或 Calling-Station-Id 是 MAC（部分企业 AP/交换机的做法）；</item>
/// <item>用户名与密码都是同一个 MAC —— 消费级 AP（如 TP-LINK）把 MAB 实现成 PAP，
/// 用 MAC 同时充当 User-Name 与 User-Password。</item>
/// </list>
/// <para>
/// 第二种形态必须与真正的 PAP 区分开：判据是「密码与用户名（或 Calling-Station-Id）是同一个 MAC」，
/// 而不是「有密码就算 PAP」。因此本认证主体的注册顺序必须排在 <see cref="PapAuthenticator"/> 之前
/// （见 RADIUS 服务的 DI 装配），否则 PAP 会先把这类请求领走。
/// </para>
/// </remarks>
public sealed partial class MacAuthenticator(IMacAuthenticator macAuthenticator) : IRadiusAuthenticator
{
    public bool CanHandle(RadiusAuthenticationContext context) => IsMacAuthentication(context);

    /// <summary>
    /// 判断一个请求是否属于 MAB 认证。
    /// </summary>
    /// <remarks>
    /// 「选择认证主体」与「按客户端允许方法做拦截」必须用同一条判据，否则会出现
    /// 「选中的是 MAB、却按 PAP 去比对客户端策略」这种自相矛盾的拒绝。
    /// </remarks>
    /// <param name="context">认证上下文。</param>
    public static bool IsMacAuthentication(RadiusAuthenticationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        // MS-CHAPv2 一定是真实用户凭证，绝不当 MAB 处理。
        if (context.MsChap2Response != null)
            return false;

        string? candidate = context.UserName ?? context.CallingStationId;
        if (candidate == null || !MacRegex().IsMatch(candidate))
            return false;

        // 形态一：没有密码，纯 MAC 身份。
        if (context.Password is null)
            return true;

        // 形态二：密码就是同一个 MAC（消费级 AP 的 PAP 式 MAB）。
        return MacRegex().IsMatch(context.Password)
               && NormalizeMac(context.Password) == NormalizeMac(candidate);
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

    /// <summary>
    /// 尝试把输入解析为合法 MAC 地址并归一化；不是合法 MAC 时返回 <c>false</c>。
    /// </summary>
    /// <param name="value">待解析文本（如 <c>AA:BB:CC:DD:EE:FF</c>）。</param>
    /// <param name="normalized">归一化结果（小写无分隔符）。</param>
    public static bool TryNormalizeMac(string? value, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(value) || !MacRegex().IsMatch(value))
            return false;

        normalized = NormalizeMac(value);
        return true;
    }

    [GeneratedRegex(@"^[0-9A-Fa-f]{2}([:-]?)[0-9A-Fa-f]{2}(\1[0-9A-Fa-f]{2}){4}$")]
    private static partial Regex MacRegex();
}
