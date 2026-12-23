using System.Net;

namespace AlphaId.Radius.Accounting;

/// <summary>
/// 一条 RADIUS 计费会话记录（Accounting-Request，RFC 2866）。
/// </summary>
/// <remarks>
/// <para>
/// RADIUS 计费由 NAS 主动上报一系列事件，构成一次会话的完整生命周期：
/// Start（会话开始）→ 若干 Interim-Update（周期性累计更新）→ Stop（会话结束）。
/// 此外还有 Accounting-On/Off（NAS 启停通知，与具体会话无关）。
/// </para>
/// <para>
/// 本实体采用「事件流」建模：每一个计费报文都落一条记录，通过
/// <see cref="AcctSessionId"/> 关联到同一次会话，通过 <see cref="StatusType"/>
/// 区分事件类型。这样既保留了原始报文的完整信息，又能按会话聚合出
/// 累计流量、时长等统计（Stop / 最后的 Interim-Update 携带累计值）。
/// </para>
/// </remarks>
public class AccountingSession
{
    /// <summary>
    /// for persistence.
    /// </summary>
    protected AccountingSession()
    {
    }

    /// <summary>
    /// 根据一条已解析的计费请求创建记录。
    /// </summary>
    /// <param name="request">计费请求上下文。</param>
    /// <param name="nasIpAddress">发起请求的 NAS 客户端来源 IP（报文套接字源地址）。</param>
    /// <param name="clientId">NAS 客户端标识；未知时为 null。</param>
    /// <param name="radiusSessionId">对应的会话聚合记录标识；尚未归并时为 null。</param>
    public AccountingSession(RadiusAccountingRequest request, IPAddress nasIpAddress, int? clientId = null, long? radiusSessionId = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(nasIpAddress);

        StatusType = request.StatusType;
        AcctSessionId = request.SessionId;
        UserName = request.UserName;
        SessionTime = request.SessionTime;
        // RADIUS 计费计数（Octets/Packets）协议上均为 4 字节无符号整数，最大 2^32-1，
        // 远在 long 范围内；实体以 long 存储以自然对应 SQL bigint。
        InputOctets = request.InputOctets;
        OutputOctets = request.OutputOctets;
        InputPackets = request.InputPackets;
        OutputPackets = request.OutputPackets;
        TerminateCause = request.TerminateCause;
        DelayTime = request.DelayTime;
        CallingStationId = request.CallingStationId;
        CalledStationId = request.CalledStationId;
        NasIdentifier = request.NasIdentifier;
        FramedIpAddress = request.FramedIpAddress;
        NasIpAddress = request.NasIpAddress ?? nasIpAddress;
        NasSourceIpAddress = nasIpAddress;
        SessionClass = request.SessionClass;
        ClientId = clientId;
        RadiusSessionId = radiusSessionId;
        WhenRecorded = DateTimeOffset.UtcNow;
    }

    /// <summary>记录标识。</summary>
    public long Id { get; protected set; }

    /// <summary>计费状态类型（Acct-Status-Type）。</summary>
    public AccountingStatusType StatusType { get; protected set; }

    /// <summary>计费会话标识（Acct-Session-Id）。</summary>
    public string? AcctSessionId { get; protected set; }

    /// <summary>用户名（User-Name）。</summary>
    public string? UserName { get; protected set; }

    /// <summary>会话时长（Acct-Session-Time，秒）。</summary>
    public long? SessionTime { get; protected set; }

    /// <summary>输入字节数（Acct-Input-Octets）。</summary>
    public long? InputOctets { get; protected set; }

    /// <summary>输出字节数（Acct-Output-Octets）。</summary>
    public long? OutputOctets { get; protected set; }

    /// <summary>输入包数（Acct-Input-Packets）。</summary>
    public long? InputPackets { get; protected set; }

    /// <summary>输出包数（Acct-Output-Packets）。</summary>
    public long? OutputPackets { get; protected set; }

    /// <summary>计费终止原因（Acct-Terminate-Cause）。</summary>
    public AccountingTerminateCause? TerminateCause { get; protected set; }

    /// <summary>计费延迟时间（Acct-Delay-Time，秒）。</summary>
    public long? DelayTime { get; protected set; }

    /// <summary>主叫站标识（Calling-Station-Id，通常是客户端 MAC）。</summary>
    public string? CallingStationId { get; protected set; }

    /// <summary>被叫站标识（Called-Station-Id，通常是 NAS/接入点标识）。</summary>
    public string? CalledStationId { get; protected set; }

    /// <summary>NAS 标识（Nas-Identifier / NAS-Port-Id）。</summary>
    public string? NasIdentifier { get; protected set; }

    /// <summary>帧 IP 地址（Framed-IP-Address，用户分配的 IP）。</summary>
    public IPAddress? FramedIpAddress { get; protected set; }

    /// <summary>报文携带的 NAS IP（NAS-IP-Address）；缺省回退为源 IP。</summary>
    public IPAddress? NasIpAddress { get; protected set; }

    /// <summary>发起报文的 NAS 套接字源 IP。</summary>
    public IPAddress? NasSourceIpAddress { get; protected set; }

    /// <summary>认证时下发的 Class 属性值，用于关联认证会话（RFC 2865 §5.25）。</summary>
    public string? SessionClass { get; protected set; }

    /// <summary>NAS 客户端标识（<see cref="RadiusClient.Id"/>）；历史记录可能为 null。</summary>
    public int? ClientId { get; protected set; }

    /// <summary>对应的会话聚合记录标识（<see cref="RadiusSession.Id"/>）；无法归并时为 null。</summary>
    public long? RadiusSessionId { get; protected set; }

    /// <summary>记录写入时间（UTC）。</summary>
    public DateTimeOffset WhenRecorded { get; protected set; }
}
