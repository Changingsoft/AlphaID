using System.Net;

namespace AlphaId.Radius.Accounting;

/// <summary>
/// RADIUS 计费会话聚合：由 Accounting-Request 事件流归并而来，一次会话一行。
/// </summary>
/// <remarks>
/// <para>
/// 事件流（<see cref="AccountingSession"/>）保留原始报文，本实体回答「会话现在是什么状态、用了多少」。
/// Start / Interim-Update 使会话处于 <see cref="RadiusSessionStatus.Online"/>，
/// Stop 使其 <see cref="RadiusSessionStatus.Closed"/>，NAS 的 Accounting-On/Off 或超时巡检
/// 使其 <see cref="RadiusSessionStatus.Stale"/>。
/// </para>
/// <para>
/// 计费计数（Octets / Packets / SessionTime）在协议上是「会话开始以来的累计值」，
/// 因此同一会话的多条事件只允许单调递增（取最大值），乱序或重传不会重复计量。
/// </para>
/// </remarks>
public class RadiusSession
{
    /// <summary>for persistence.</summary>
    protected RadiusSession()
    {
    }

    /// <summary>
    /// 根据一条计费请求创建会话聚合行。
    /// </summary>
    /// <param name="clientId">NAS 客户端标识。</param>
    /// <param name="request">计费请求上下文。</param>
    /// <param name="nasSourceIpAddress">发起请求的 NAS 套接字源 IP。</param>
    /// <param name="subjectId">归属主体（NaturalPerson.Id）；无法识别时为 null。</param>
    /// <param name="now">当前 UTC 时间。</param>
    /// <param name="periodKey">会话开始时间所属计费周期键（yyyyMM）。</param>
    /// <param name="startedAt">会话开始时间；缺省为 <paramref name="now"/>。</param>
    public RadiusSession(
        int clientId,
        RadiusAccountingRequest request,
        IPAddress nasSourceIpAddress,
        string? subjectId,
        DateTimeOffset now,
        string periodKey,
        DateTimeOffset? startedAt = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(nasSourceIpAddress);

        if (string.IsNullOrWhiteSpace(request.SessionId))
            throw new ArgumentException("计费请求缺少 Acct-Session-Id，无法归并会话。", nameof(request));

        ClientId = clientId;
        AcctSessionId = request.SessionId;
        SessionClass = request.SessionClass;
        SubjectId = subjectId;
        UserName = request.UserName;
        CallingStationId = request.CallingStationId;
        CalledStationId = request.CalledStationId;
        NasIdentifier = request.NasIdentifier;
        FramedIpAddress = request.FramedIpAddress;
        NasIpAddress = request.NasIpAddress ?? nasSourceIpAddress;
        PeriodKey = periodKey;
        Status = request.StatusType == AccountingStatusType.Stop
            ? RadiusSessionStatus.Closed
            : RadiusSessionStatus.Online;
        StartedAt = startedAt ?? now;
        LastSeenAt = now;
        ClosedAt = Status == RadiusSessionStatus.Closed ? now : null;
        InputOctets = request.InputOctets ?? 0;
        OutputOctets = request.OutputOctets ?? 0;
        InputPackets = request.InputPackets ?? 0;
        OutputPackets = request.OutputPackets ?? 0;
        SessionTime = request.SessionTime ?? 0;
        TerminateCause = request.TerminateCause;
    }

    /// <summary>记录标识。</summary>
    public long Id { get; protected set; }

    /// <summary>NAS 客户端标识（<see cref="RadiusClient.Id"/>）。</summary>
    public int ClientId { get; protected set; }

    /// <summary>计费会话标识（Acct-Session-Id）。</summary>
    public string AcctSessionId { get; protected set; } = null!;

    /// <summary>认证会话 Class 属性值（认证成功时下发、计费报文原样回传）。</summary>
    public string? SessionClass { get; protected set; }

    /// <summary>归属主体（NaturalPerson.Id）；无法识别时为 null。</summary>
    public string? SubjectId { get; protected set; }

    /// <summary>用户名（User-Name）。MAB 场景可能是 MAC。</summary>
    public string? UserName { get; protected set; }

    /// <summary>主叫站标识（Calling-Station-Id，通常是客户端 MAC）。</summary>
    public string? CallingStationId { get; protected set; }

    /// <summary>被叫站标识（Called-Station-Id）。</summary>
    public string? CalledStationId { get; protected set; }

    /// <summary>NAS 标识（Nas-Identifier / NAS-Port-Id）。</summary>
    public string? NasIdentifier { get; protected set; }

    /// <summary>帧 IP 地址（Framed-IP-Address，用户分配的 IP）。</summary>
    public IPAddress? FramedIpAddress { get; protected set; }

    /// <summary>NAS IP 地址（NAS-IP-Address；缺省回退为源 IP）。</summary>
    public IPAddress? NasIpAddress { get; protected set; }

    /// <summary>会话聚合状态。</summary>
    public RadiusSessionStatus Status { get; protected set; }

    /// <summary>会话开始时间（UTC）。</summary>
    public DateTimeOffset StartedAt { get; protected set; }

    /// <summary>最近一次收到该会话计费报文的时间（UTC）。</summary>
    public DateTimeOffset LastSeenAt { get; protected set; }

    /// <summary>会话结束（或判定失效）时间（UTC）。</summary>
    public DateTimeOffset? ClosedAt { get; protected set; }

    /// <summary>计费周期键（会话开始时间所在自然月，yyyyMM）。</summary>
    public string PeriodKey { get; protected set; } = null!;

    /// <summary>会话累计输入字节数（Acct-Input-Octets，用户 → 网络，上行）。</summary>
    public long InputOctets { get; protected set; }

    /// <summary>会话累计输出字节数（Acct-Output-Octets，网络 → 用户，下行）。</summary>
    public long OutputOctets { get; protected set; }

    /// <summary>会话累计输入包数（Acct-Input-Packets）。</summary>
    public long InputPackets { get; protected set; }

    /// <summary>会话累计输出包数（Acct-Output-Packets）。</summary>
    public long OutputPackets { get; protected set; }

    /// <summary>会话时长（Acct-Session-Time，秒）。</summary>
    public long SessionTime { get; protected set; }

    /// <summary>计费终止原因（Acct-Terminate-Cause）。</summary>
    public AccountingTerminateCause? TerminateCause { get; protected set; }
}
