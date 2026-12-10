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

    /// <summary>
    /// RADIUS 单属性值（EAP-Message）的承载上限（字节）。RFC 3579 §3.1 规定属性值长度字段为 1 字节，
    /// 最大 255，扣去类型(1) + 长度(1) 头后为 253 字节。
    /// </summary>
    public const int MaxAttributeValueLength = 253;

    /// <summary>
    /// 把一个 EAP 消息按 253 字节拆成多个 RADIUS EAP-Message 属性（RFC 3579 属性层分片）。
    /// </summary>
    /// <remarks>
    /// TLS 握手数据（ServerHello + 证书链）远大于单属性 253 字节上限，必须拆成多个
    /// EAP-Message 属性按顺序承载；接收侧按属性出现顺序拼接还原。
    /// </remarks>
    /// <param name="eapMessage">完整 EAP 消息。</param>
    /// <returns>一个或多个 EAP-Message 属性（按顺序）。</returns>
    public static List<RadiusAttribute> SplitIntoAttributes(ReadOnlySpan<byte> eapMessage)
    {
        var attributes = new List<RadiusAttribute>();
        int offset = 0;
        while (offset < eapMessage.Length)
        {
            int count = Math.Min(MaxAttributeValueLength, eapMessage.Length - offset);
            attributes.Add(new RadiusAttribute(RadiusAttributeType.EapMessage, eapMessage.Slice(offset, count)));
            offset += count;
        }
        return attributes;
    }

    /// <summary>
    /// 从 RADIUS 报文的所有 EAP-Message 属性中按顺序拼接还原完整 EAP 消息（RFC 3579 属性层重组）。
    /// </summary>
    /// <param name="packet">RADIUS 报文。</param>
    /// <returns>拼接后的完整 EAP 消息；若无 EAP-Message 属性则返回空数组。</returns>
    public static byte[] JoinFromAttributes(RadiusPacket packet)
    {
        var eapAttributes = packet.GetAttributes(RadiusAttributeType.EapMessage).ToList();
        if (eapAttributes.Count == 0)
            return [];

        int totalLength = eapAttributes.Sum(a => a.Value.Length);
        var result = new byte[totalLength];
        int offset = 0;
        foreach (var attr in eapAttributes)
        {
            attr.Value.CopyTo(result, offset);
            offset += attr.Value.Length;
        }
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
