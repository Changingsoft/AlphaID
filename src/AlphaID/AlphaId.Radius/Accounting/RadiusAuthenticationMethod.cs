namespace AlphaId.Radius.Accounting;

/// <summary>
/// RADIUS 认证方式，用于在认证日志中区分请求实际走的认证协议。
/// </summary>
public enum RadiusAuthenticationMethod
{
    /// <summary>无法识别（未匹配到任何认证主体）。</summary>
    Unknown = 0,

    /// <summary>PAP（账号 + 明文密码）。</summary>
    Pap = 1,

    /// <summary>MS-CHAPv2（单轮挑战-响应）。</summary>
    MsChapV2 = 2,

    /// <summary>PEAP（EAP-TLS 隧道内 MS-CHAPv2）。</summary>
    Peap = 3,

    /// <summary>MAB（MAC Authentication Bypass，按设备 MAC 接入）。</summary>
    Mab = 4,
}
