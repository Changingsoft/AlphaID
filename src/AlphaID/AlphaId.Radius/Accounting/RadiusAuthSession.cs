namespace AlphaId.Radius.Accounting;

/// <summary>
/// RADIUS 认证会话记录：认证成功时落一条，保存下发给 NAS 的 Class 属性值及对应的归属主体，
/// 供后续计费报文按 Class 关联到用户（RFC 2865 §5.25）。
/// </summary>
public class RadiusAuthSession
{
    /// <summary>for persistence.</summary>
    protected RadiusAuthSession()
    {
    }

    /// <summary>
    /// 创建一条认证会话记录。
    /// </summary>
    /// <param name="authClass">下发给 NAS 的 Class 属性值。</param>
    /// <param name="clientId">NAS 客户端标识。</param>
    /// <param name="authMethod">本次认证使用的认证方式。</param>
    /// <param name="userName">用户名。</param>
    /// <param name="callingStationId">终端 MAC（归一化小写无分隔符；不可解析时保留原值）。</param>
    /// <param name="subjectId">归属主体（NaturalPerson.Id）；无法识别时为 null。</param>
    /// <param name="whenAuthenticated">认证成功时间（UTC）。</param>
    /// <param name="reservationExpiresAt">并发名额预留过期时间（UTC）；过期且未绑定计费会话的认证会话不再占用并发名额。</param>
    public RadiusAuthSession(
        string authClass,
        int clientId,
        RadiusAuthenticationMethod authMethod,
        string? userName,
        string? callingStationId,
        string? subjectId,
        DateTimeOffset whenAuthenticated,
        DateTime? reservationExpiresAt = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(authClass);

        AuthClass = authClass;
        ClientId = clientId;
        AuthMethod = authMethod;
        UserName = userName;
        CallingStationId = callingStationId;
        SubjectId = subjectId;
        WhenAuthenticated = whenAuthenticated;
        ReservationExpiresAt = reservationExpiresAt;
    }

    /// <summary>记录标识。</summary>
    public long Id { get; protected set; }

    /// <summary>认证会话 Class 属性值（<c>auth-</c> + 32 位十六进制）。</summary>
    public string AuthClass { get; protected set; } = null!;

    /// <summary>NAS 客户端标识。</summary>
    public int ClientId { get; protected set; }

    /// <summary>认证方式（PAP / MS-CHAPv2 / PEAP / MAB）。</summary>
    public RadiusAuthenticationMethod AuthMethod { get; protected set; }

    /// <summary>用户名（User-Name）。MAB 场景可能是 MAC。</summary>
    public string? UserName { get; protected set; }

    /// <summary>终端 MAC（归一化小写无分隔符；不可解析时保留原值）。</summary>
    public string? CallingStationId { get; protected set; }

    /// <summary>归属主体（NaturalPerson.Id）；无法识别时为 null。</summary>
    public string? SubjectId { get; protected set; }

    /// <summary>认证成功时间（UTC）。</summary>
    public DateTimeOffset WhenAuthenticated { get; protected set; }

    /// <summary>
    /// 并发名额预留过期时间（UTC）：认证准入时写入（认证时刻 + 预留有效期）；
    /// 过期且尚未绑定到在线计费会话的认证会话不再占用并发名额。历史记录可能为 null。
    /// </summary>
    public DateTime? ReservationExpiresAt { get; protected set; }

    /// <summary>
    /// 生成新的 Class 属性值：<c>auth-</c> 前缀 + 32 位十六进制 GUID，全局唯一且可辨识来源。
    /// </summary>
    public static string NewAuthClass() => $"auth-{Guid.NewGuid():N}";
}
