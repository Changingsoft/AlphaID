namespace AlphaId.RadiusService.Accounting;

/// <summary>
/// 认证准入结果：通过时返回下发给 NAS 的 Class 属性值；拒绝时返回提示消息（Reply-Message）。
/// </summary>
/// <param name="Allowed">是否准入。</param>
/// <param name="AuthClass">通过时下发给 NAS 的 Class 属性值（<c>auth-</c> + 32 位十六进制）。</param>
/// <param name="RejectMessage">拒绝时的提示消息（Reply-Message 文案）。</param>
public sealed record RadiusAuthAdmission(bool Allowed, string? AuthClass, string? RejectMessage)
{
    /// <summary>准入通过。</summary>
    public static RadiusAuthAdmission Approved(string authClass) => new(true, authClass, null);

    /// <summary>准入拒绝。</summary>
    public static RadiusAuthAdmission Rejected(string rejectMessage) => new(false, null, rejectMessage);
}
