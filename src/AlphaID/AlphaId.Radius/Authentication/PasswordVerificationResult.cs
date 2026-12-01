namespace AlphaId.Radius.Authentication;

/// <summary>
/// 表示账号密码验证的结果。
/// </summary>
public sealed class PasswordVerificationResult
{
    private PasswordVerificationResult(bool success, string? reason)
    {
        Success = success;
        Reason = reason;
    }

    /// <summary>验证是否通过。</summary>
    public bool Success { get; }

    /// <summary>失败原因（可选，用于日志/审计）。</summary>
    public string? Reason { get; }

    /// <summary>验证通过。</summary>
    public static PasswordVerificationResult Succeeded { get; } = new(true, null);

    /// <summary>验证失败。</summary>
    public static PasswordVerificationResult Failed(string? reason = null) => new(false, reason);
}
