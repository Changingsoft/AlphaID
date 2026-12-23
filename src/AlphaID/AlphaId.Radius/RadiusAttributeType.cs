namespace AlphaId.Radius;

/// <summary>
/// RADIUS 属性类型（Attribute Type）常量，定义于 RFC 2865 / RFC 2866 / RFC 2868 / RFC 2869 / RFC 3579 等。
/// </summary>
/// <remarks>
/// 属性编号为 1 字节无符号整数，线格式为 <c>Type(1) + Length(1) + Value</c>。
/// Microsoft 扩展属性（MS-CHAP 等）不在本类中——它们是 Vendor-Specific（type 26）属性，
/// 见 <see cref="MsChapVendorTypes"/>。
/// </remarks>
public static class RadiusAttributeType
{
    // ── RFC 2865：基础认证/授权属性 ──────────────────────────────────────────

    /// <summary>用户名（RFC 2865 §5.1）。</summary>
    public const byte UserName = 1;

    /// <summary>用户密码（RFC 2865 §5.2，经 MD5 + 共享密钥加密）。</summary>
    public const byte UserPassword = 2;

    /// <summary>CHAP 密码（RFC 2865 §5.3）。</summary>
    public const byte ChapPassword = 3;

    /// <summary>NAS IP 地址（RFC 2865 §5.4）。</summary>
    public const byte NasIpAddress = 4;

    /// <summary>NAS 端口（RFC 2865 §5.5）。</summary>
    public const byte NasPort = 5;

    /// <summary>服务类型（RFC 2865 §5.6）。</summary>
    public const byte ServiceType = 6;

    /// <summary>帧协议（RFC 2865 §5.7，PPP=1/SLIP=2 等）。</summary>
    public const byte FramedProtocol = 7;

    /// <summary>帧 IP 地址（RFC 2865 §5.8，下发或上报用户 IP）。</summary>
    public const byte FramedIpAddress = 8;

    /// <summary>帧 IP 掩码（RFC 2865 §5.9）。</summary>
    public const byte FramedIpNetmask = 9;

    /// <summary>帧路由（RFC 2865 §5.10）。</summary>
    public const byte FramedRouting = 10;

    /// <summary>过滤器标识（RFC 2865 §5.11，用于下发 ACL/用户组）。</summary>
    public const byte FilterId = 11;

    /// <summary>帧 MTU（RFC 2865 §5.12，NAS 与服务器间数据链路 MTU）。</summary>
    public const byte FramedMtu = 12;

    /// <summary>帧压缩（RFC 2865 §5.13）。</summary>
    public const byte FramedCompression = 13;

    /// <summary>登录 IP 主机（RFC 2865 §5.14）。</summary>
    public const byte LoginIpHost = 14;

    /// <summary>登录服务（RFC 2865 §5.15）。</summary>
    public const byte LoginService = 15;

    /// <summary>登录 TCP 端口（RFC 2865 §5.16）。</summary>
    public const byte LoginTcpPort = 16;

    /// <summary>回复消息（RFC 2865 §5.18，向客户端返回文本）。</summary>
    public const byte ReplyMessage = 18;

    /// <summary>回叫号码（RFC 2865 §5.19）。</summary>
    public const byte CallbackNumber = 19;

    /// <summary>回叫标识（RFC 2865 §5.20）。</summary>
    public const byte CallbackId = 20;

    /// <summary>帧路由（RFC 2865 §5.22）。</summary>
    public const byte FramedRoute = 22;

    /// <summary>状态（RFC 2865 §5.24，多轮认证的会话令牌）。</summary>
    public const byte State = 24;

    /// <summary>类（RFC 2865 §5.25，服务器下发给客户端、后续回传）。</summary>
    public const byte Class = 25;

    /// <summary>厂商自定义属性（RFC 2865 §5.26，Vendor-Specific）。承载各厂商扩展（如 MS-CHAP）。</summary>
    public const byte VendorSpecific = 26;

    /// <summary>会话超时（RFC 2865 §5.27，用户最大在线时长，秒）。</summary>
    public const byte SessionTimeout = 27;

    /// <summary>闲置超时（RFC 2865 §5.28，闲置切断时间，秒）。</summary>
    public const byte IdleTimeout = 28;

    /// <summary>终止动作（RFC 2865 §5.29，会话超时后的处理方式）。</summary>
    public const byte TerminationAction = 29;

    /// <summary>被叫站标识（RFC 2865 §5.30，常含 NAS 接口 MAC）。</summary>
    public const byte CalledStationId = 30;

    /// <summary>主叫站标识（RFC 2865 §5.31，常含客户端 MAC）。</summary>
    public const byte CallingStationId = 31;

    /// <summary>NAS 标识符（RFC 2865 §5.32）。</summary>
    public const byte NasIdentifier = 32;

    /// <summary>代理状态（RFC 2865 §5.33，代理服务器透传用）。</summary>
    public const byte ProxyState = 33;

    /// <summary>CHAP 挑战值（RFC 2865 §5.40）。若报文缺此属性，挑战值取自 Request Authenticator。</summary>
    public const byte ChapChallenge = 60;

    /// <summary>NAS 端口类型（RFC 2865 §5.41，如 Ethernet=15）。</summary>
    public const byte NasPortType = 61;

    /// <summary>端口限制（RFC 2865 §5.44）。</summary>
    public const byte PortLimit = 62;

    // ── RFC 2866：计费（Accounting）属性 ────────────────────────────────────

    /// <summary>计费状态类型（RFC 2866 §5.1，Start=1/Stop=2/Interim-Update=3）。</summary>
    public const byte AcctStatusType = 40;

    /// <summary>计费延迟时间（RFC 2866 §5.2）。</summary>
    public const byte AcctDelayTime = 41;

    /// <summary>计费输入字节数（RFC 2866 §5.3）。</summary>
    public const byte AcctInputOctets = 42;

    /// <summary>计费输出字节数（RFC 2866 §5.4）。</summary>
    public const byte AcctOutputOctets = 43;

    /// <summary>计费会话标识（RFC 2866 §5.5）。</summary>
    public const byte AcctSessionId = 44;

    /// <summary>计费认证方式（RFC 2866 §5.6）。</summary>
    public const byte AcctAuthentic = 45;

    /// <summary>计费会话时长（RFC 2866 §5.7，秒）。</summary>
    public const byte AcctSessionTime = 46;

    /// <summary>计费输入包数（RFC 2866 §5.8）。</summary>
    public const byte AcctInputPackets = 47;

    /// <summary>计费输出包数（RFC 2866 §5.9）。</summary>
    public const byte AcctOutputPackets = 48;

    /// <summary>计费终止原因（RFC 2866 §5.10）。</summary>
    public const byte AcctTerminateCause = 49;

    /// <summary>计费多会话标识（RFC 2866 §5.11）。</summary>
    public const byte AcctMultiSessionId = 50;

    /// <summary>计费链路计数（RFC 2866 §5.12）。</summary>
    public const byte AcctLinkCount = 51;

    // ── RFC 2868：隧道（Tunnel）属性 ────────────────────────────────────────

    /// <summary>隧道类型（RFC 2868 §3.1，如 VLAN=13）。</summary>
    public const byte TunnelType = 64;

    /// <summary>隧道媒介类型（RFC 2868 §3.2，如 802=6）。</summary>
    public const byte TunnelMediumType = 65;

    /// <summary>隧道私有组标识（RFC 2868 §3.5，用于下发动态 VLAN ID）。</summary>
    public const byte TunnelPrivateGroupId = 81;

    // ── RFC 2869：RADIUS 扩展属性 ───────────────────────────────────────────

    /// <summary>EAP 消息（RFC 3579，用于 EAP/PEAP）。</summary>
    public const byte EapMessage = 79;

    /// <summary>消息认证器（RFC 3579，EAP 报文的 HMAC-MD5）。</summary>
    public const byte MessageAuthenticator = 80;

    /// <summary>计费更新间隔（RFC 2869 §5.28，秒）。</summary>
    public const byte AcctInterimInterval = 85;

    /// <summary>NAS 端口标识（RFC 2869 §5.12，端口名/标识串）。</summary>
    public const byte NasPortId = 87;

    // ── RFC 5176：动态授权扩展 ──────────────────────────────────────────────

    /// <summary>错误原因（RFC 5176 §3.10，用于 Disconnect-NAK / CoA-NAK 说明拒绝原因）。</summary>
    public const byte ErrorCause = 101;
}
