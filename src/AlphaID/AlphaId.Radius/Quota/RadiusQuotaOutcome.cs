namespace AlphaId.Radius.Quota;

/// <summary>
/// 配额判定结果：放行（可附带要下发的 RADIUS 属性）或拒绝（带提示消息）。
/// </summary>
public sealed class RadiusQuotaOutcome
{
    private RadiusQuotaOutcome(bool allowed, string? replyMessage, IReadOnlyList<RadiusAttribute> attributes)
    {
        Allowed = allowed;
        ReplyMessage = replyMessage;
        Attributes = attributes;
    }

    /// <summary>是否允许接入。</summary>
    public bool Allowed { get; }

    /// <summary>拒绝时的提示消息（Reply-Message）；放行时为 null。</summary>
    public string? ReplyMessage { get; }

    /// <summary>放行时附加到 Access-Accept 的属性（Session-Timeout、限速 / 门户属性）。</summary>
    public IReadOnlyList<RadiusAttribute> Attributes { get; }

    /// <summary>放行。</summary>
    /// <param name="attributes">附加属性（可空）。</param>
    public static RadiusQuotaOutcome Allow(IReadOnlyList<RadiusAttribute>? attributes = null)
        => new(true, null, attributes ?? []);

    /// <summary>拒绝。</summary>
    /// <param name="replyMessage">通过 Reply-Message 返回给 NAS 的提示。</param>
    public static RadiusQuotaOutcome Reject(string replyMessage)
        => new(false, replyMessage, []);
}
