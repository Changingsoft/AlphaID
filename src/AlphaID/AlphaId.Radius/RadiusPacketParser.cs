namespace AlphaId.Radius;

/// <summary>
/// RADIUS 报文解析器。
/// </summary>
public static class RadiusPacketParser
{
    /// <summary>
    /// 从字节序列解析一个 RADIUS 报文。
    /// </summary>
    /// <param name="data">报文字节。</param>
    /// <returns>解析出的报文。</returns>
    /// <exception cref="RadiusFormatException">报文格式不合法。</exception>
    public static RadiusPacket Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length < 20)
            throw new RadiusFormatException("报文长度不足 20 字节。");

        var code = (RadiusCode)data[0];
        byte identifier = data[1];
        int length = (data[2] << 8) | data[3];

        if (length < 20 || length > 4096)
            throw new RadiusFormatException($"报文长度字段非法：{length}。");
        if (length > data.Length)
            throw new RadiusFormatException($"报文长度字段（{length}）超过实际数据长度（{data.Length}）。");

        byte[] authenticator = data.Slice(4, RadiusAuthenticator.Length).ToArray();

        var attributes = new List<RadiusAttribute>();
        int offset = 20;
        while (offset < length)
        {
            byte type = data[offset];
            byte attrLength = data[offset + 1];
            if (attrLength < 2)
                throw new RadiusFormatException($"属性长度字段非法：{attrLength}。");
            if (offset + attrLength > length)
                throw new RadiusFormatException("属性长度超出报文边界。");

            byte[] value = data.Slice(offset + 2, attrLength - 2).ToArray();
            attributes.Add(new RadiusAttribute(type, value));
            offset += attrLength;
        }

        if (offset != length)
            throw new RadiusFormatException("属性解析后偏移与报文长度不一致。");

        return new RadiusPacket(code, identifier, authenticator, attributes);
    }
}

/// <summary>
/// 表示 RADIUS 报文格式错误。
/// </summary>
public class RadiusFormatException : Exception
{
    public RadiusFormatException(string message) : base(message)
    {
    }
}
