namespace AlphaId.Radius.Quota;

/// <summary>
/// NAS 侧「仅留认证页」能力的表达方式（配置在 <see cref="RadiusClient"/> 上）。
/// </summary>
public enum PortalMode : int
{
    /// <summary>不支持：超限后降级为拒绝。</summary>
    None = 0,

    /// <summary>通过标准 Filter-Id 属性引用 NAS 上预置的门户白名单 ACL。</summary>
    FilterId = 1,

    /// <summary>通过 RFC 3580 的 Tunnel 属性把终端放入只放行门户的 VLAN。</summary>
    DynamicVlan = 2,

    /// <summary>通过 Cisco-AVPair 的 url-redirect / url-redirect-acl 把 HTTP 重定向到门户。</summary>
    CiscoUrlRedirect = 3,
}
