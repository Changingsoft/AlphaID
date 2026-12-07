namespace AlphaId.Radius.Authentication;

/// <summary>
/// RADIUS 客户端允许的认证方法集合（可按位组合）。
/// </summary>
/// <remarks>
/// <para>
/// 用 <c>[Flags]</c> 枚举作为「允许哪些认证方法」的单一事实来源，取代此前的
/// 两个布尔（密码认证 / MAC 认证）与一个逗号分隔的协议字符串——那套表达语义重叠、
/// 且存在互相矛盾的可能。四种认证方法各占一位，便于位运算判断与 EF 单列存储。
/// </para>
/// </remarks>
[Flags]
public enum RadiusAuthenticationMethodFlags
{
    /// <summary>不显式允许任何方法。</summary>
    None = 0,

    /// <summary>PAP（账号 + 明文密码）。</summary>
    Pap = 1 << 0,

    /// <summary>MS-CHAPv2（单轮挑战-响应）。</summary>
    MsChapV2 = 1 << 1,

    /// <summary>PEAP（EAP-TLS 隧道内 MS-CHAPv2）。</summary>
    Peap = 1 << 2,

    /// <summary>MAB（MAC Authentication Bypass，按设备 MAC 接入）。</summary>
    Mab = 1 << 3,
}
