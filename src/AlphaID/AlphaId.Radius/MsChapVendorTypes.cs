namespace AlphaId.Radius;

/// <summary>
/// Microsoft Vendor-Specific 属性（RFC 2548，Vendor-Id = 311）的 Vendor-Type 常量。
/// </summary>
/// <remarks>
/// MS-CHAP 系列属性并非标准 RADIUS 属性，而是通过 <c>Type=26</c> 的 Vendor-Specific 属性承载，
/// 其 Vendor-Id 为 311（Microsoft 的 IANA Private Enterprise Number），子属性的 Vendor-Type 取值如下。
/// </remarks>
public static class MsChapVendorTypes
{
    /// <summary>MS-CHAP-Challenge（RFC 2548 Vendor-Type 11，16 字节挑战）。</summary>
    public const byte MsChapChallenge = 11;

    /// <summary>MS-CHAP2-Response（RFC 2548 Vendor-Type 25，50 字节响应）。</summary>
    public const byte MsChap2Response = 25;

    /// <summary>MS-CHAP2-Success（RFC 2548 Vendor-Type 26，42 字节认证器响应）。</summary>
    public const byte MsChapSuccess = 26;

    /// <summary>MS-MPPE-Send-Key（RFC 2548 Vendor-Type 16，加密数据链路时下发的发送密钥）。</summary>
    public const byte MsMppeSendKey = 16;

    /// <summary>MS-MPPE-Recv-Key（RFC 2548 Vendor-Type 17，加密数据链路时下发的接收密钥）。</summary>
    public const byte MsMppeRecvKey = 17;
}
