namespace AlphaId.Radius.Authentication;

/// <summary>
/// RADIUS 认证结果。
/// </summary>
public sealed class RadiusAuthenticationResult
{
    private RadiusAuthenticationResult(bool succeeded, string? replyMessage, byte[]? msChapSuccess, byte[]? msChapError, byte[]? mppeSendKey, byte[]? mppeRecvKey)
    {
        Succeeded = succeeded;
        ReplyMessage = replyMessage;
        MsChapSuccess = msChapSuccess;
        MsChapError = msChapError;
        MppeSendKey = mppeSendKey;
        MppeRecvKey = mppeRecvKey;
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
    /// MS-MPPE 发送密钥（32 字节，RFC 2548 Vendor-Type 16）。仅 WPA-Enterprise（EAP-MSCHAPv2）成功时非空。
    /// </summary>
    public byte[]? MppeSendKey { get; }

    /// <summary>
    /// MS-MPPE 接收密钥（32 字节，RFC 2548 Vendor-Type 17）。仅 WPA-Enterprise（EAP-MSCHAPv2）成功时非空。
    /// </summary>
    public byte[]? MppeRecvKey { get; }

    /// <summary>
    /// 创建一个认证成功的结果。
    /// </summary>
    public static RadiusAuthenticationResult Success(string? replyMessage = null, byte[]? msChapSuccess = null, byte[]? mppeSendKey = null, byte[]? mppeRecvKey = null)
        => new(true, replyMessage, msChapSuccess, null, mppeSendKey, mppeRecvKey);

    /// <summary>
    /// 创建一个认证失败的结果。
    /// </summary>
    public static RadiusAuthenticationResult Fail(string? replyMessage = null, byte[]? msChapError = null)
        => new(false, replyMessage, null, msChapError, null, null);
}
