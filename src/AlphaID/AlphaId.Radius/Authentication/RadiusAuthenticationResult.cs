namespace AlphaId.Radius.Authentication;

/// <summary>
/// RADIUS 认证结果。
/// </summary>
public sealed class RadiusAuthenticationResult
{
    private RadiusAuthenticationResult(bool succeeded, string? replyMessage, byte[]? msChapSuccess, byte[]? msChapError)
    {
        Succeeded = succeeded;
        ReplyMessage = replyMessage;
        MsChapSuccess = msChapSuccess;
        MsChapError = msChapError;
    }

    /// <summary>
    /// 认证是否成功。
    /// </summary>
    public bool Succeeded { get; }

    /// <summary>
    /// 回复消息（Reply-Message 属性，用于向客户端返回提示文本）。
    /// </summary>
    public string? ReplyMessage { get; }

    /// <summary>
    /// MS-CHAPv2 成功载荷（Ms-Chap-Success 属性，认证成功时使用）。
    /// </summary>
    public byte[]? MsChapSuccess { get; }

    /// <summary>
    /// MS-CHAPv2 错误载荷（Ms-Chap-Error 属性，认证失败时使用）。
    /// </summary>
    public byte[]? MsChapError { get; }

    /// <summary>
    /// 创建一个认证成功的结果。
    /// </summary>
    public static RadiusAuthenticationResult Success(string? replyMessage = null, byte[]? msChapSuccess = null)
        => new(true, replyMessage, msChapSuccess, null);

    /// <summary>
    /// 创建一个认证失败的结果。
    /// </summary>
    public static RadiusAuthenticationResult Fail(string? replyMessage = null, byte[]? msChapError = null)
        => new(false, replyMessage, null, msChapError);
}
