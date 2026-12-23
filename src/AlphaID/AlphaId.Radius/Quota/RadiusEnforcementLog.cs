using System.Net;

namespace AlphaId.Radius.Quota;

/// <summary>
/// 动态授权（Disconnect / CoA）执行审计记录：每一次向 NAS 发送的断开或限速请求落一条。
/// </summary>
public class RadiusEnforcementLog
{
    /// <summary>for persistence.</summary>
    protected RadiusEnforcementLog()
    {
    }

    /// <summary>
    /// 创建一条执行审计记录。
    /// </summary>
    public RadiusEnforcementLog(
        string? subjectId,
        string? periodKey,
        long radiusSessionId,
        string? acctSessionId,
        int clientId,
        IPAddress? nasIpAddress,
        string? userName,
        RadiusEnforcementKind kind,
        bool succeeded,
        int? responseCode,
        int? errorCause,
        string? failureReason,
        DateTime whenRecordedUtc)
    {
        SubjectId = subjectId;
        PeriodKey = periodKey;
        RadiusSessionId = radiusSessionId;
        AcctSessionId = acctSessionId;
        ClientId = clientId;
        NasIpAddress = nasIpAddress;
        UserName = userName;
        Kind = kind;
        Succeeded = succeeded;
        ResponseCode = responseCode;
        ErrorCause = errorCause;
        FailureReason = failureReason;
        WhenRecorded = whenRecordedUtc;
    }

    /// <summary>记录标识。</summary>
    public long Id { get; protected set; }

    /// <summary>主体标识（手动下线且主体未知时为 null）。</summary>
    public string? SubjectId { get; protected set; }

    /// <summary>计费周期键（yyyyMM）。</summary>
    public string? PeriodKey { get; protected set; }

    /// <summary>会话聚合记录标识（<see cref="RadiusSession.Id"/>）。</summary>
    public long RadiusSessionId { get; protected set; }

    /// <summary>计费会话标识（Acct-Session-Id）。</summary>
    public string? AcctSessionId { get; protected set; }

    /// <summary>NAS 客户端标识。</summary>
    public int ClientId { get; protected set; }

    /// <summary>NAS 的 IP 地址。</summary>
    public IPAddress? NasIpAddress { get; protected set; }

    /// <summary>用户名。</summary>
    public string? UserName { get; protected set; }

    /// <summary>执行动作类型。</summary>
    public RadiusEnforcementKind Kind { get; protected set; }

    /// <summary>NAS 是否确认执行（收到 ACK）。</summary>
    public bool Succeeded { get; protected set; }

    /// <summary>NAS 响应码（41/42/44/45）；无响应时为 null。</summary>
    public int? ResponseCode { get; protected set; }

    /// <summary>NAK 携带的 Error-Cause（RFC 5176 §3.10）。</summary>
    public int? ErrorCause { get; protected set; }

    /// <summary>失败原因。</summary>
    public string? FailureReason { get; protected set; }

    /// <summary>记录时间（UTC）。</summary>
    public DateTime WhenRecorded { get; protected set; }
}
