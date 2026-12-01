namespace AlphaId.Radius;

/// <summary>
/// 表示一个 RADIUS 属性（Attribute）。
/// </summary>
/// <remarks>
/// 属性采用 TLV 编码：类型（1 字节）+ 长度（1 字节，含类型与长度自身）+ 值（变长）。
/// </remarks>
public sealed class RadiusAttribute
{
    /// <summary>
    /// 使用类型与值创建一个属性。
    /// </summary>
    /// <param name="type">属性类型。</param>
    /// <param name="value">属性值（原始字节）。</param>
    public RadiusAttribute(byte type, ReadOnlySpan<byte> value)
    {
        if (value.Length > 253)
            throw new ArgumentOutOfRangeException(nameof(value), "属性值长度不能超过 253 字节。");

        Type = type;
        Value = value.ToArray();
    }

    /// <summary>
    /// 使用类型与字符串值创建一个属性（按 UTF-8 编码）。
    /// </summary>
    /// <param name="type">属性类型。</param>
    /// <param name="value">字符串值。</param>
    public RadiusAttribute(byte type, string value)
        : this(type, System.Text.Encoding.UTF8.GetBytes(value))
    {
    }

    /// <summary>
    /// 属性类型。
    /// </summary>
    public byte Type { get; }

    /// <summary>
    /// 属性值（原始字节）。
    /// </summary>
    public byte[] Value { get; }

    /// <summary>
    /// 以 UTF-8 解码属性值。
    /// </summary>
    public string GetString() => System.Text.Encoding.UTF8.GetString(Value);

    /// <summary>
    /// 编码为字节序列（不含填充）。
    /// </summary>
    public byte[] Encode()
    {
        // 长度 = 2（类型 + 长度）+ 值长度。
        int length = Value.Length + 2;
        var result = new byte[length];
        result[0] = Type;
        result[1] = (byte)length;
        Value.CopyTo(result, 2);
        return result;
    }
}
