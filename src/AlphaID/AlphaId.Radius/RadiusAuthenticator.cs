using System.Security.Cryptography;
using System.Text;

namespace AlphaId.Radius;

/// <summary>
/// 提供 RADIUS 认证器（Authenticator）的计算能力。
/// </summary>
/// <remarks>
/// 认证器是 16 字节的报文完整性摘要，其计算方式因报文类型而异：
/// <list type="bullet">
///   <item>Access-Request：随机生成的 16 字节请求认证器。</item>
///   <item>响应报文（Accept/Reject/Challenge）：MD5(Code + Identifier + Length + RequestAuthenticator + Attributes + SharedSecret)。</item>
///   <item>Accounting-Request：整个报文（认证器字段置零）+ 共享密钥的 MD5。</item>
/// </list>
/// </remarks>
public static class RadiusAuthenticator
{
    /// <summary>认证器长度（字节）。</summary>
    public const int Length = 16;

    /// <summary>User-Password 明文密码的最大长度（字节，RFC 2865 §5.2）。</summary>
    public const int MaxPasswordLength = 128;

    /// <summary>
    /// 生成一个随机的请求认证器。
    /// </summary>
    public static byte[] CreateRequest() => RandomNumberGenerator.GetBytes(Length);

    /// <summary>
    /// 计算响应报文的认证器。
    /// </summary>
    /// <param name="code">报文类型。</param>
    /// <param name="identifier">报文标识。</param>
    /// <param name="requestAuthenticator">请求认证器（来自对应的 Access-Request）。</param>
    /// <param name="attributes">响应报文携带的属性。</param>
    /// <param name="sharedSecret">共享密钥。</param>
    public static byte[] ComputeResponse(RadiusCode code,
        byte identifier,
        ReadOnlySpan<byte> requestAuthenticator,
        IReadOnlyList<RadiusAttribute> attributes,
        string sharedSecret)
    {
        int attributesLength = attributes.Sum(a => a.Value.Length + 2);
        // 报文总长度 = 20（头）+ 属性长度。
        int packetLength = 20 + attributesLength;

        var buffer = new byte[packetLength + Encoding.UTF8.GetByteCount(sharedSecret)];
        int offset = 0;

        buffer[offset++] = (byte)code;
        buffer[offset++] = identifier;
        // 长度字段（大端序）。
        buffer[offset++] = (byte)(packetLength >> 8);
        buffer[offset++] = (byte)(packetLength & 0xFF);
        // 请求认证器。
        requestAuthenticator.CopyTo(buffer.AsSpan(offset, Length));
        offset += Length;
        // 属性。
        foreach (var attribute in attributes)
        {
            byte[] encoded = attribute.Encode();
            encoded.CopyTo(buffer, offset);
            offset += encoded.Length;
        }
        // 共享密钥。
        offset += Encoding.UTF8.GetBytes(sharedSecret, 0, sharedSecret.Length, buffer, offset);

        return MD5.HashData(buffer.AsSpan(0, offset));
    }

    /// <summary>
    /// 计算 EAP 报文要求的 Message-Authenticator（RFC 3579）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// Message-Authenticator 是 16 字节的 HMAC-MD5，密钥为共享密钥，输入为整个 RADIUS 报文
    /// （Code + Identifier + Length + Authenticator + Attributes + Message-Authenticator 属性），
    /// 其中 Message-Authenticator 属性的 16 字节值在计算时置零。
    /// </para>
    /// <para>
    /// 所有携带 EAP-Message 属性的 Access-Request / Access-Challenge / Access-Accept / Access-Reject
    /// 都必须附带该属性；接收方应校验其正确性，防止伪造与篡改。
    /// </para>
    /// </remarks>
    /// <param name="code">报文类型。</param>
    /// <param name="identifier">报文标识。</param>
    /// <param name="requestAuthenticator">请求认证器（Access-Request 的 16 字节认证器；响应报文中为请求认证器）。</param>
    /// <param name="attributes">报文携带的全部属性（含 Message-Authenticator 属性本身）。</param>
    /// <param name="sharedSecret">共享密钥。</param>
    /// <returns>16 字节的 Message-Authenticator 值。</returns>
    public static byte[] ComputeMessageAuthenticator(RadiusCode code,
        byte identifier,
        ReadOnlySpan<byte> requestAuthenticator,
        IReadOnlyList<RadiusAttribute> attributes,
        string sharedSecret)
    {
        int attributesLength = attributes.Sum(a => a.Value.Length + 2);
        int packetLength = 20 + attributesLength;

        var buffer = new byte[packetLength];
        int offset = 0;

        buffer[offset++] = (byte)code;
        buffer[offset++] = identifier;
        buffer[offset++] = (byte)(packetLength >> 8);
        buffer[offset++] = (byte)(packetLength & 0xFF);
        requestAuthenticator.CopyTo(buffer.AsSpan(offset, Length));
        offset += Length;

        foreach (var attribute in attributes)
        {
            byte[] encoded = attribute.Encode();
            // Message-Authenticator 属性的值在计算时置零。
            if (attribute.Type == RadiusAttributeType.MessageAuthenticator)
                Array.Clear(encoded, 2, encoded.Length - 2);

            encoded.CopyTo(buffer, offset);
            offset += encoded.Length;
        }

        byte[] key = Encoding.UTF8.GetBytes(sharedSecret);
        return HMACMD5.HashData(key, buffer);
    }

    /// <summary>
    /// 校验 EAP 报文中的 Message-Authenticator 是否正确。
    /// </summary>
    public static bool VerifyMessageAuthenticator(RadiusCode code,
        byte identifier,
        ReadOnlySpan<byte> requestAuthenticator,
        IReadOnlyList<RadiusAttribute> attributes,
        string sharedSecret,
        ReadOnlySpan<byte> expected)
    {
        if (expected.Length != Length)
            return false;

        byte[] computed = ComputeMessageAuthenticator(code, identifier, requestAuthenticator, attributes, sharedSecret);
        return CryptographicOperations.FixedTimeEquals(computed, expected);
    }

    /// <summary>
    /// 使用共享密钥加密用户密码（RFC 2865 User-Password 属性）。
    /// </summary>
    /// <param name="password">明文密码。</param>
    /// <param name="sharedSecret">共享密钥。</param>
    /// <param name="requestAuthenticator">请求认证器。</param>
    public static byte[] EncryptPassword(string password, string sharedSecret, ReadOnlySpan<byte> requestAuthenticator)
    {
        byte[] passwordBytes = Encoding.UTF8.GetBytes(password);

        // RFC 2865 §5.2：明文密码最长 128 字节（加密后 String 字段为 16~128 字节）。
        // 超长密码会产生越界的 User-Password 属性，与真实 NAS 互通时会被拒。
        if (passwordBytes.Length > MaxPasswordLength)
            throw new ArgumentOutOfRangeException(nameof(password),
                $"密码过长：明文 {passwordBytes.Length} 字节，超过 RFC 2865 上限 {MaxPasswordLength} 字节。");

        // 补齐到 16 字节的倍数。
        int paddedLength = (passwordBytes.Length / Length + 1) * Length;
        if (passwordBytes.Length % Length == 0)
            paddedLength = passwordBytes.Length == 0 ? Length : passwordBytes.Length;

        var padded = new byte[paddedLength];
        passwordBytes.CopyTo(padded, 0);

        byte[] secretBytes = Encoding.UTF8.GetBytes(sharedSecret);
        var result = new byte[paddedLength];

        byte[] b1 = MD5.HashData(secretBytes.Concat(requestAuthenticator.ToArray()).ToArray());
        for (int i = 0; i < paddedLength; i += Length)
        {
            int blockSize = Math.Min(Length, paddedLength - i);
            for (int j = 0; j < blockSize; j++)
            {
                result[i + j] = (byte)(padded[i + j] ^ b1[j]);
            }
            // 下一个 b1 = MD5(secret + 上一个密文块)。
            byte[] cipherBlock = result.AsSpan(i, blockSize).ToArray();
            b1 = MD5.HashData(secretBytes.Concat(cipherBlock).ToArray());
        }

        return result;
    }

    /// <summary>
    /// 使用共享密钥解密用户密码（RFC 2865 User-Password 属性）。
    /// </summary>
    public static string DecryptPassword(ReadOnlySpan<byte> encrypted,
        string sharedSecret,
        ReadOnlySpan<byte> requestAuthenticator)
    {
        byte[] secretBytes = Encoding.UTF8.GetBytes(sharedSecret);
        var decrypted = new byte[encrypted.Length];

        byte[] b1 = MD5.HashData(secretBytes.Concat(requestAuthenticator.ToArray()).ToArray());
        for (int i = 0; i < encrypted.Length; i += Length)
        {
            int blockSize = Math.Min(Length, encrypted.Length - i);
            for (int j = 0; j < blockSize; j++)
            {
                decrypted[i + j] = (byte)(encrypted[i + j] ^ b1[j]);
            }
            // 下一个 b1 = MD5(secret + 上一个密文块)。
            byte[] cipherBlock = encrypted.Slice(i, blockSize).ToArray();
            b1 = MD5.HashData(secretBytes.Concat(cipherBlock).ToArray());
        }

        // 去除末尾的 NUL 填充。
        int end = decrypted.Length;
        while (end > 0 && decrypted[end - 1] == 0)
            end--;

        return Encoding.UTF8.GetString(decrypted, 0, end);
    }
}
