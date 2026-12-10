namespace AlphaId.Radius;

/// <summary>
/// 表示一个 RADIUS 报文。
/// </summary>
public sealed class RadiusPacket
{
    /// <summary>
    /// 使用类型、标识、认证器与属性创建一个报文。
    /// </summary>
    /// <param name="code">报文类型。</param>
    /// <param name="identifier">报文标识（用于请求/响应配对）。</param>
    /// <param name="authenticator">16 字节认证器。</param>
    /// <param name="attributes">属性集合。</param>
    public RadiusPacket(RadiusCode code, byte identifier, byte[] authenticator, IEnumerable<RadiusAttribute>? attributes = null)
    {
        if (authenticator.Length != RadiusAuthenticator.Length)
            throw new ArgumentException($"认证器必须为 {RadiusAuthenticator.Length} 字节。", nameof(authenticator));

        Code = code;
        Identifier = identifier;
        Authenticator = authenticator;
        Attributes = attributes?.ToList() ?? [];
    }

    /// <summary>
    /// 报文类型。
    /// </summary>
    public RadiusCode Code { get; }

    /// <summary>
    /// 报文标识。
    /// </summary>
    public byte Identifier { get; }

    /// <summary>
    /// 16 字节认证器。
    /// </summary>
    public byte[] Authenticator { get; }

    /// <summary>
    /// 属性集合。
    /// </summary>
    public List<RadiusAttribute> Attributes { get; }

    /// <summary>
    /// 获取指定类型的第一个属性；若不存在则返回 null。
    /// </summary>
    public RadiusAttribute? GetAttribute(byte type) => Attributes.FirstOrDefault(a => a.Type == type);

    /// <summary>
    /// 获取指定类型的所有属性。
    /// </summary>
    public IEnumerable<RadiusAttribute> GetAttributes(byte type) => Attributes.Where(a => a.Type == type);

    /// <summary>
    /// 获取指定类型属性的字符串值；若不存在则返回 null。
    /// </summary>
    public string? GetString(byte type) => GetAttribute(type)?.GetString();

    /// <summary>
    /// RADIUS 报文（RFC 2865 §3）长度字段为 2 字节，故单报文最大长度为 4096 字节。
    /// </summary>
    public const int MaxPacketLength = 4096;

    /// <summary>
    /// 编码为字节序列。
    /// </summary>
    /// <exception cref="InvalidOperationException">报文长度超过 4096 字节（RADIUS 单报文上限）。</exception>
    public byte[] Encode()
    {
        int attributesLength = Attributes.Sum(a => a.Value.Length + 2);
        int packetLength = 20 + attributesLength;

        if (packetLength > MaxPacketLength)
            throw new InvalidOperationException(
                $"RADIUS 报文长度 {packetLength} 超过上限 {MaxPacketLength} 字节，需在上层做 EAP 分片。");

        var result = new byte[packetLength];
        result[0] = (byte)Code;
        result[1] = Identifier;
        result[2] = (byte)(packetLength >> 8);
        result[3] = (byte)(packetLength & 0xFF);
        Authenticator.CopyTo(result, 4);

        int offset = 20;
        foreach (var attribute in Attributes)
        {
            byte[] encoded = attribute.Encode();
            encoded.CopyTo(result, offset);
            offset += encoded.Length;
        }

        return result;
    }
}
