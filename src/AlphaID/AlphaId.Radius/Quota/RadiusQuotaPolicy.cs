namespace AlphaId.Radius.Quota;

/// <summary>
/// RADIUS 用量配额策略：按主体（<c>NaturalPerson.Id</c>）配置每个自然月的上行/下行流量上限
/// 以及超限后的动作。没有策略或策略未启用 = 不限制。
/// </summary>
public class RadiusQuotaPolicy
{
    /// <summary>for persistence.</summary>
    protected RadiusQuotaPolicy()
    {
    }

    /// <summary>
    /// 为指定主体创建一条配额策略（默认启用、动作拒绝）。
    /// </summary>
    /// <param name="subjectId">主体标识（NaturalPerson.Id）。</param>
    public RadiusQuotaPolicy(string subjectId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subjectId);

        SubjectId = subjectId;
        Enabled = true;
        Action = QuotaAction.Reject;
        WhenCreated = DateTimeOffset.UtcNow;
        // 新建即视为一次修改：避免界面把修改时间显示成 0001-01-01。
        WhenChanged = WhenCreated;
    }

    /// <summary>记录标识。</summary>
    public long Id { get; protected set; }

    /// <summary>主体标识（<c>NaturalPerson.Id</c>），一个主体至多一条策略。</summary>
    public string SubjectId { get; set; } = null!;

    /// <summary>是否启用。停用后等同于无策略。</summary>
    public bool Enabled { get; set; }

    /// <summary>上行（用户 → 网络）月配额（字节）。null 表示不限制上行。</summary>
    public long? UplinkQuotaBytes { get; set; }

    /// <summary>下行（网络 → 用户）月配额（字节）。null 表示不限制下行。</summary>
    public long? DownlinkQuotaBytes { get; set; }

    /// <summary>超出任一方向配额后的动作。</summary>
    public QuotaAction Action { get; set; }

    /// <summary>限速动作使用的 Filter-Id（NAS 上预置的限速策略名称）；<see cref="ThrottleMode.FilterId"/> 时必填。</summary>
    public string? ThrottleFilterId { get; set; }

    /// <summary>仅留认证页使用的 Filter-Id / 重定向 ACL 名称。</summary>
    public string? PortalFilterId { get; set; }

    /// <summary>仅留认证页使用 Dynamic VLAN 时的 VLAN ID（1–4094）。</summary>
    public int? PortalVlanId { get; set; }

    /// <summary>仅留认证页使用 Cisco URL 重定向时的门户地址。</summary>
    public string? PortalUrl { get; set; }

    /// <summary>并发在线终端上限（按终端 MAC 去重）；null 或 ≤0 表示不限制。</summary>
    public int? MaxConcurrentTerminals { get; set; }

    /// <summary>备注。</summary>
    public string? Remark { get; set; }

    /// <summary>创建时间（UTC）。</summary>
    public DateTimeOffset WhenCreated { get; protected set; }

    /// <summary>最后修改时间（UTC）。</summary>
    public DateTimeOffset WhenChanged { get; set; }

    /// <summary>
    /// 判断本期累计用量是否已达到或超出配额（任一方向达到即视为超限）。
    /// </summary>
    public bool IsOverLimit(long uplinkOctets, long downlinkOctets)
        => (UplinkQuotaBytes.HasValue && uplinkOctets >= UplinkQuotaBytes.Value)
           || (DownlinkQuotaBytes.HasValue && downlinkOctets >= DownlinkQuotaBytes.Value);
}
