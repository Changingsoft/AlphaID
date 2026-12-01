namespace AlphaId.Radius.Eap;

/// <summary>
/// EAP（Extensible Authentication Protocol，RFC 3748）消息编解码。
/// </summary>
public static class EapMessage
{
    /// <summary>EAP 请求类型。</summary>
    public const byte CodeRequest = 1;

    /// <summary>EAP 响应类型。</summary>
    public const byte CodeResponse = 2;

    /// <summary>EAP 成功类型。</summary>
    public const byte CodeSuccess = 3;

    /// <summary>EAP 失败类型。</summary>
    public const byte CodeFailure = 4;

    /// <summary>EAP 类型：身份（Identity）。</summary>
    public const byte TypeIdentity = 1;

    /// <summary>EAP 类型：PEAP。</summary>
    public const byte TypePeap = 25;

    /// <summary>EAP 类型：MS-CHAPv2。</summary>
    public const byte TypeMsChapV2 = 26;

    /// <summary>
    /// EAP 消息头（4 字节）：Code + Identifier + Length。
    /// </summary>
    public readonly record struct Header(byte Code, byte Identifier, int Length);

    /// <summary>
    /// 解析 EAP 消息头。
    /// </summary>
    public static Header ParseHeader(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4)
            throw new EapFormatException("EAP 消息长度不足 4 字节。");

        byte code = data[0];
        byte identifier = data[1];
        int length = (data[2] << 8) | data[3];

        if (length < 4 || length > data.Length)
            throw new EapFormatException($"EAP 长度字段非法：{length}。");

        return new Header(code, identifier, length);
    }

    /// <summary>
    /// 构建一个 EAP 消息（请求/响应/成功/失败）。
    /// </summary>
    public static byte[] Build(byte code, byte identifier, ReadOnlySpan<byte> payload = default)
    {
        int length = 4 + payload.Length;
        var result = new byte[length];
        result[0] = code;
        result[1] = identifier;
        result[2] = (byte)(length >> 8);
        result[3] = (byte)(length & 0xFF);
        payload.CopyTo(result.AsSpan(4));
        return result;
    }
}

/// <summary>
/// 表示 EAP 消息格式错误。
/// </summary>
public class EapFormatException : Exception
{
    public EapFormatException(string message) : base(message)
    {
    }
}
