namespace AlphaId.Radius;

/// <summary>
/// RADIUS 属性类型（Attribute Type）常量，定义于 RFC 2865 / RFC 2866 等。
/// </summary>
public static class RadiusAttributeType
{
    /// <summary>用户名（RFC 2865）。</summary>
    public const byte UserName = 1;

    /// <summary>用户密码（RFC 2865，经 MD5 + 共享密钥加密）。</summary>
    public const byte UserPassword = 2;

    /// <summary>CHAP 密码（RFC 2865）。</summary>
    public const byte ChapPassword = 3;

    /// <summary>NAS IP 地址（RFC 2865）。</summary>
    public const byte NasIpAddress = 4;

    /// <summary>NAS 端口（RFC 2865）。</summary>
    public const byte NasPort = 5;

    /// <summary>服务类型（RFC 2865）。</summary>
    public const byte ServiceType = 6;

    /// <summary>回复消息（RFC 2865，用于向客户端返回文本）。</summary>
    public const byte ReplyMessage = 18;

    /// <summary>状态（RFC 2865）。</summary>
    public const byte State = 24;

    /// <summary>会话超时（RFC 2865）。</summary>
    public const byte SessionTimeout = 27;

    /// <summary>被叫站标识（RFC 2865，常含 MAC 地址）。</summary>
    public const byte CalledStationId = 30;

    /// <summary>主叫站标识（RFC 2865，常含 MAC 地址）。</summary>
    public const byte CallingStationId = 31;

    /// <summary>NAS 标识符（RFC 2865）。</summary>
    public const byte NasIdentifier = 32;

    /// <summary>EAP 消息（RFC 3579，用于 EAP/PEAP）。</summary>
    public const byte EapMessage = 79;

    /// <summary>消息认证器（RFC 3579，EAP 报文的 HMAC-MD5）。</summary>
    public const byte MessageAuthenticator = 80;

    /// <summary>MS-CHAP 挑战（RFC 2548）。</summary>
    public const byte MsChapChallenge = 60;

    /// <summary>MS-CHAP 响应（RFC 2548）。</summary>
    public const byte MsChapResponse = 1;

    /// <summary>MS-CHAP 2 响应（RFC 2548）。</summary>
    public const byte MsChap2Response = 25;

    /// <summary>MS-CHAP 成功（RFC 2548）。</summary>
    public const byte MsChapSuccess = 26;

    /// <summary>MS-CHAP 错误（RFC 2548）。</summary>
    public const byte MsChapError = 27;
}
