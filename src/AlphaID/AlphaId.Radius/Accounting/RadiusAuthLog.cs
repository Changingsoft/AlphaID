using System.Net;

namespace AlphaId.Radius.Accounting;

/// <summary>
/// 一条 RADIUS 认证日志记录（每次真实执行认证落一条）。
/// </summary>
/// <remarks>
/// <para>
/// 区别于 <see cref="AccountingSession"/>（计费事件流），本实体记录认证阶段的结果，
/// 供管理中心追溯「谁、何时、通过什么方式、从哪个 NAS、认证是否成功、失败原因」。
/// </para>
/// <para>
/// 只在认证真正执行时落一条（重传命中响应缓存时不会重复执行认证，也就不会重复落日志）。
/// </para>
/// </remarks>
public class RadiusAuthLog
{
    /// <summary>for persistence.</summary>
    protected RadiusAuthLog()
    {
    }

    public RadiusAuthLog(
        RadiusAuthenticationMethod authMethod,
        RadiusClient client,
        IPAddress sourceIp,
        string? userName,
        string? callingStationId,
        bool succeeded,
        string? failureReason)
    {
        ArgumentNullException.ThrowIfNull(client);

        AuthMethod = authMethod;
        ClientId = client.Id;
        ClientName = client.Name;
        SourceIp = sourceIp;
        UserName = userName;
        CallingStationId = callingStationId;
        Succeeded = succeeded;
        FailureReason = failureReason;
        WhenRecorded = DateTimeOffset.UtcNow;
    }

    /// <summary>记录标识。</summary>
    public long Id { get; protected set; }

    /// <summary>认证方式（PAP / MS-CHAPv2 / PEAP / MAB）。</summary>
    public RadiusAuthenticationMethod AuthMethod { get; protected set; }

    /// <summary>NAS 客户端标识。</summary>
    public int ClientId { get; protected set; }

    /// <summary>NAS 客户端名称（冗余快照，客户端改名后日志仍可读）。</summary>
    public string ClientName { get; protected set; } = string.Empty;

    /// <summary>发起请求的 NAS 来源 IP。</summary>
    public IPAddress SourceIp { get; protected set; } = IPAddress.None;

    /// <summary>用户名（User-Name）。MAB 场景可能为空或为 MAC。</summary>
    public string? UserName { get; protected set; }

    /// <summary>主叫站标识（Calling-Station-Id，通常是客户端 MAC）。</summary>
    public string? CallingStationId { get; protected set; }

    /// <summary>认证是否成功。</summary>
    public bool Succeeded { get; protected set; }

    /// <summary>失败原因（仅认证失败时非空）。</summary>
    public string? FailureReason { get; protected set; }

    /// <summary>记录写入时间（UTC）。</summary>
    public DateTimeOffset WhenRecorded { get; protected set; }
}
