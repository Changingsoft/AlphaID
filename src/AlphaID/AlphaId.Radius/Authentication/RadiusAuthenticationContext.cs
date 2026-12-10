namespace AlphaId.Radius.Authentication;

/// <summary>
/// RADIUS 认证请求的上下文，包含从 Access-Request 报文中提取的、供认证主体使用的信息。
/// </summary>
public sealed class RadiusAuthenticationContext
{
    /// <summary>
    /// 用户名（User-Name 属性）。对于 MAB（MAC 认证）场景，可能为 MAC 地址或为空。
    /// </summary>
    public string? UserName { get; init; }

    /// <summary>
    /// 明文密码（PAP，经共享密钥解密后）。仅 PAP 场景下非空。
    /// </summary>
    public string? Password { get; init; }

    /// <summary>
    /// 主叫站标识（Calling-Station-Id，通常是客户端的 MAC 地址）。
    /// </summary>
    public string? CallingStationId { get; init; }

    /// <summary>
    /// 被叫站标识（Called-Station-Id，通常是 NAS/接入点的标识）。
    /// </summary>
    public string? CalledStationId { get; init; }

    /// <summary>
    /// NAS 标识（Nas-Identifier）或 IP 地址。
    /// </summary>
    public string? NasIdentifier { get; init; }

    /// <summary>
    /// MS-CHAPv2 挑战值（Ms-Chap-Challenge 属性，16 字节）。仅 MS-CHAPv2 场景下非空。
    /// </summary>
    public byte[]? MsChapChallenge { get; init; }

    /// <summary>
    /// MS-CHAPv2 响应（Ms-Chap2-Response 属性，50 字节：Ident + Flags + PeerChallenge + Reserved + NTResponse）。仅 MS-CHAPv2 场景下非空。
    /// </summary>
    public byte[]? MsChap2Response { get; init; }
}
