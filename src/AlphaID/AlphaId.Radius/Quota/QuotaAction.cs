namespace AlphaId.Radius.Quota;

/// <summary>
/// 超出用量配额后的动作。
/// </summary>
public enum QuotaAction : int
{
    /// <summary>拒绝接入：认证时直接返回 Access-Reject。</summary>
    Reject = 1,

    /// <summary>限速：认证放行时下发 NAS 侧限速策略属性（Filter-Id）。</summary>
    Throttle = 2,

    /// <summary>仅留认证页：认证放行但只允许访问门户（Dynamic VLAN / 白名单 Filter-Id / 重定向）。</summary>
    PortalOnly = 3,
}
