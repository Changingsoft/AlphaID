namespace AlphaId.Radius.CoA;

/// <summary>
/// 动态授权（Disconnect / CoA）发送结果。
/// </summary>
/// <param name="Succeeded">是否收到并校验通过 ACK。</param>
/// <param name="ResponseCode">NAS 响应码（ACK / NAK）；超时或发送失败时为 null。</param>
/// <param name="ErrorCause">NAK 携带的 Error-Cause（RFC 5176 §3.10）；无则为 null。</param>
/// <param name="FailureReason">失败原因描述；成功时为 null。</param>
public sealed record RadiusCoAResult(bool Succeeded, RadiusCode? ResponseCode, int? ErrorCause, string? FailureReason)
{
    /// <summary>NAS 返回 ACK。</summary>
    public static RadiusCoAResult Success(RadiusCode responseCode) => new(true, responseCode, null, null);

    /// <summary>NAS 返回 NAK。</summary>
    public static RadiusCoAResult Nak(RadiusCode responseCode, int? errorCause)
        => new(false, responseCode, errorCause,
            errorCause.HasValue
                ? $"NAS 返回 {responseCode}（Error-Cause={errorCause}）。"
                : $"NAS 返回 {responseCode}。");

    /// <summary>未能得到有效响应（超时 / 发送失败 / 校验失败等）。</summary>
    public static RadiusCoAResult Failure(string reason) => new(false, null, null, reason);
}
