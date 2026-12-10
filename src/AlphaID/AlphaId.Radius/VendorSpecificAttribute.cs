using System.Buffers.Binary;

namespace AlphaId.Radius;

/// <summary>
/// RADIUS Vendor-Specific 属性（RFC 2865 §5.26）。
/// </summary>
/// <remarks>
/// <para>
/// 标准 RADIUS 属性中 <c>Type = 26</c> 表示 Vendor-Specific 属性，用于承载各厂商自定义的扩展属性
/// （如 Microsoft 的 MS-CHAP / MS-MPPE，Vendor-Id = 311）。其值域由以下结构组成：
/// </para>
/// <code>
///   Vendor-Id（4 字节，网络字节序）
///   后接一个或多个子属性：Vendor-Type（1）+ Vendor-Length（1）+ Vendor-Value（变长）
/// </code>
/// <para>
/// 其中 Vendor-Length 为子属性的总长度（含 Vendor-Type 与 Vendor-Length 自身，最小为 2）；
/// Vendor-Type 取值范围 0..255（若 Vendor-Type 为 26 且 Vendor-Length &gt; 2，还可进一步嵌套）。
/// 同一属性内多个子属性必须共享同一个 Vendor-Id（RFC 2865 §5.26）。
/// </para>
/// </remarks>
public sealed class VendorSpecificAttribute
{
    /// <summary>
    /// Microsoft 的 IANA SMI 私有企业编号（RFC 2548 规定的 Vendor-Id = 311）。
    /// </summary>
    public const uint MicrosoftVendorId = 311;

    /// <summary>
    /// 创建一个空的 Vendor-Specific 属性容器。
    /// </summary>
    /// <param name="vendorId">厂商编号（4 字节无符号整数，IANA Private Enterprise Number）。</param>
    public VendorSpecificAttribute(uint vendorId)
    {
        VendorId = vendorId;
    }

    /// <summary>
    /// 厂商编号（IANA Private Enterprise Number）。
    /// </summary>
    public uint VendorId { get; }

    /// <summary>
    /// 子属性列表（Vendor-Type → Vendor-Value）。
    /// </summary>
    public List<KeyValuePair<byte, byte[]>> SubAttributes { get; } = [];

    /// <summary>
    /// 便捷构造：创建一个含单个子属性的 Vendor-Specific 属性。
    /// </summary>
    /// <param name="vendorId">厂商编号。</param>
    /// <param name="vendorType">子属性类型（Vendor-Type）。</param>
    /// <param name="value">子属性值。</param>
    public static VendorSpecificAttribute Create(uint vendorId, byte vendorType, ReadOnlySpan<byte> value)
    {
        var vsa = new VendorSpecificAttribute(vendorId);
        vsa.Add(vendorType, value);
        return vsa;
    }

    /// <summary>
    /// 追加一个子属性。
    /// </summary>
    /// <param name="vendorType">子属性类型（Vendor-Type）。</param>
    /// <param name="value">子属性值。</param>
    public void Add(byte vendorType, ReadOnlySpan<byte> value)
    {
        // 子属性总长度 = 2（Vendor-Type + Vendor-Length）+ 值长度，须 ≤ 255（Vendor-Length 为 1 字节）。
        if (value.Length > 253)
            throw new ArgumentOutOfRangeException(nameof(value), "Vendor 子属性值长度不能超过 253 字节。");

        SubAttributes.Add(new KeyValuePair<byte, byte[]>(vendorType, value.ToArray()));
    }

    /// <summary>
    /// 获取指定 Vendor-Type 的第一个子属性值；不存在返回 null。
    /// </summary>
    public byte[]? Get(byte vendorType)
    {
        foreach (var sub in SubAttributes)
            if (sub.Key == vendorType)
                return sub.Value;
        return null;
    }

    /// <summary>
    /// 编码为 Vendor-Specific 属性的值域（不含外层 Type/Length）。
    /// </summary>
    /// <returns>Vendor-Id（4 字节）+ 全部子属性的字节序列。</returns>
    /// <exception cref="InvalidOperationException">属性值域超过 253 字节（单个 RADIUS 属性上限）。</exception>
    public byte[] EncodeValue()
    {
        int subLength = SubAttributes.Sum(s => s.Value.Length + 2);
        int total = 4 + subLength;

        if (total > RadiusAttribute.MaxValueLength)
            throw new InvalidOperationException(
                $"Vendor-Specific 属性值域 {total} 字节超过单属性上限 {RadiusAttribute.MaxValueLength} 字节，请拆分多个属性。");

        var result = new byte[total];
        BinaryPrimitives.WriteUInt32BigEndian(result, VendorId);

        int offset = 4;
        foreach (var sub in SubAttributes)
        {
            result[offset] = sub.Key;                       // Vendor-Type
            result[offset + 1] = (byte)(sub.Value.Length + 2); // Vendor-Length
            sub.Value.CopyTo(result, offset + 2);
            offset += sub.Value.Length + 2;
        }

        return result;
    }

    /// <summary>
    /// 从值域字节解析 Vendor-Specific 属性。
    /// </summary>
    /// <param name="value">Vendor-Specific 属性的值域（Vendor-Id + 子属性）。</param>
    /// <exception cref="RadiusFormatException">值域格式非法。</exception>
    public static VendorSpecificAttribute Parse(ReadOnlySpan<byte> value)
    {
        if (value.Length < 5)
            throw new RadiusFormatException("Vendor-Specific 属性值域长度不足（至少 Vendor-Id 4 字节 + 1 个子属性）。");

        uint vendorId = BinaryPrimitives.ReadUInt32BigEndian(value);
        var vsa = new VendorSpecificAttribute(vendorId);

        int offset = 4;
        while (offset < value.Length)
        {
            byte vendorType = value[offset];
            byte vendorLength = value[offset + 1];
            if (vendorLength < 2)
                throw new RadiusFormatException($"Vendor 子属性长度字段非法：{vendorLength}。");
            if (offset + vendorLength > value.Length)
                throw new RadiusFormatException("Vendor 子属性长度超出属性值域边界。");

            byte[] vendorValue = value.Slice(offset + 2, vendorLength - 2).ToArray();
            vsa.SubAttributes.Add(new KeyValuePair<byte, byte[]>(vendorType, vendorValue));
            offset += vendorLength;
        }

        if (offset != value.Length)
            throw new RadiusFormatException("Vendor 子属性解析后偏移与值域长度不一致。");

        return vsa;
    }

    /// <summary>
    /// 将本 Vendor-Specific 属性包装为标准的 <c>Type=26</c> RADIUS 属性。
    /// </summary>
    public RadiusAttribute ToRadiusAttribute()
        => new(RadiusAttributeType.VendorSpecific, EncodeValue());
}
