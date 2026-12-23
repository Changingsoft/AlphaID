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
    /// 计算「请求认证器字段为 MD5 摘要」类请求报文的认证器：RFC 2866 的 Accounting-Request
    /// 与 RFC 5176 的 Disconnect-Request / CoA-Request 使用同一公式：
    /// <c>MD5(Code + Identifier + Length + 16 字节零 + Attributes + SharedSecret)</c>。
    /// </summary>
    /// <param name="code">报文类型（AccountingRequest / DisconnectRequest / CoaRequest）。</param>
    /// <param name="identifier">报文标识。</param>
    /// <param name="attributes">请求携带的全部属性。</param>
    /// <param name="sharedSecret">共享密钥。</param>
    public static byte[] ComputeRequestAuthenticator(RadiusCode code,
        byte identifier,
        IReadOnlyList<RadiusAttribute> attributes,
        string sharedSecret)
    {
        int attributesLength = attributes.Sum(a => a.Value.Length + 2);
        int packetLength = 20 + attributesLength;

        var buffer = new byte[packetLength + Encoding.UTF8.GetByteCount(sharedSecret)];
        int offset = 0;

        buffer[offset++] = (byte)code;
        buffer[offset++] = identifier;
        buffer[offset++] = (byte)(packetLength >> 8);
        buffer[offset++] = (byte)(packetLength & 0xFF);

        // 认证器字段（16 字节）在计算时置零。
        Array.Clear(buffer, offset, Length);
        offset += Length;

        foreach (var attribute in attributes)
        {
            byte[] encoded = attribute.Encode();
            encoded.CopyTo(buffer, offset);
            offset += encoded.Length;
        }

        offset += Encoding.UTF8.GetBytes(sharedSecret, 0, sharedSecret.Length, buffer, offset);
        return MD5.HashData(buffer.AsSpan(0, offset));
    }

    /// <summary>
    /// 计算 Accounting-Request 报文的认证器（RFC 2866 §3）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// Accounting-Request 的认证器与 Access-Request 不同：它不是随机数，而是
    /// <c>MD5(Code + Identifier + Length + 16 字节零 + Attributes + SharedSecret)</c>，
    /// 其中「16 字节零」对应报文头中认证器字段的位置（计算时置零）。
    /// </para>
    /// <para>
    /// Accounting-Response 的认证器则是请求认证器的原样回显（见
    /// <see cref="ComputeAccountingResponse"/>），因此这里无需为响应单独计算。
    /// </para>
    /// </remarks>
    /// <param name="identifier">报文标识。</param>
    /// <param name="attributes">Accounting-Request 携带的全部属性。</param>
    /// <param name="sharedSecret">共享密钥。</param>
    /// <returns>16 字节的 Accounting-Request 认证器。</returns>
    public static byte[] ComputeAccountingRequest(byte identifier,
        IReadOnlyList<RadiusAttribute> attributes,
        string sharedSecret)
        => ComputeRequestAuthenticator(RadiusCode.AccountingRequest, identifier, attributes, sharedSecret);

    /// <summary>
    /// 校验 Accounting-Request 的认证器是否正确（RFC 2866 §3）。
    /// </summary>
    public static bool VerifyAccountingRequest(byte identifier,
        IReadOnlyList<RadiusAttribute> attributes,
        string sharedSecret,
        ReadOnlySpan<byte> expected)
    {
        if (expected.Length != Length)
            return false;

        byte[] computed = ComputeAccountingRequest(identifier, attributes, sharedSecret);
        return CryptographicOperations.FixedTimeEquals(computed, expected);
    }

    /// <summary>
    /// 计算 Accounting-Response 的认证器（RFC 2866 §4.1）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 与 Access-Accept 等响应报文相同：
    /// <c>MD5(Code + Identifier + Length + RequestAuthenticator + Attributes + SharedSecret)</c>，
    /// 其中 <c>RequestAuthenticator</c> 取自对应 Accounting-Request 的 Authenticator 字段，
    /// <c>Attributes</c> 为响应报文自身的属性（通常为空）。
    /// </para>
    /// <para>
    /// 注意：不是把请求认证器原样复制到响应中——那样 NAS 计算的响应认证器会与服务端不一致，
    /// 从而丢弃响应并持续重传同一计费请求。
    /// </para>
    /// </remarks>
    /// <param name="identifier">报文标识（与请求一致）。</param>
    /// <param name="requestAuthenticator">Accounting-Request 的 16 字节认证器。</param>
    /// <param name="sharedSecret">共享密钥。</param>
    /// <param name="attributes">Accounting-Response 携带的属性；无属性时为 <c>null</c>。</param>
    /// <returns>16 字节的响应认证器。</returns>
    public static byte[] ComputeAccountingResponse(
        byte identifier,
        ReadOnlySpan<byte> requestAuthenticator,
        string sharedSecret,
        IReadOnlyList<RadiusAttribute>? attributes = null)
        => ComputeResponse(
            RadiusCode.AccountingResponse,
            identifier,
            requestAuthenticator,
            attributes ?? [],
            sharedSecret);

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

    /// <summary>
    /// 使用共享密钥加密 MS-MPPE 密钥（RFC 2548 §2.4.2 / §2.4.3）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// MS-MPPE-Send-Key / MS-MPPE-Recv-Key 属性的 String 字段明文为：
    /// <c>Key-Length(1) + Key(变长) + Padding(至 16 的倍数)</c>，其中 Key-Length 为 Key 的字节数。
    /// 加密算法与 User-Password 相同的 MD5 流密码链式加密，但首块额外拼接 2 字节 Salt：
    /// <c>b(1)=MD5(S+R+Salt)</c>，<c>c(1)=p(1)^b(1)</c>，后续 <c>b(i)=MD5(S+c(i-1))</c>。
    /// </para>
    /// <para>
    /// 返回值为「2 字节 Salt（最高位置 1）+ 加密后的 String」。调用方应将其作为
    /// Vendor-Specific（Vendor-Id=311）子属性 MS-MPPE-Send-Key(16)/Recv-Key(17) 的值。
    /// </para>
    /// </remarks>
    /// <param name="key">待加密的密钥（32 字节）。</param>
    /// <param name="sharedSecret">共享密钥。</param>
    /// <param name="requestAuthenticator">对应 Access-Request 的 16 字节认证器。</param>
    /// <returns>Salt(2) + 加密密文。</returns>
    public static byte[] EncryptMppeKey(ReadOnlySpan<byte> key, string sharedSecret, ReadOnlySpan<byte> requestAuthenticator)
    {
        // 明文 = Key-Length(1) + Key + 补零至 16 的倍数。
        int plaintextLength = 1 + key.Length;
        int paddedLength = (plaintextLength / Length + 1) * Length;
        var plaintext = new byte[paddedLength];
        plaintext[0] = (byte)key.Length; // Key-Length
        key.CopyTo(plaintext.AsSpan(1));

        // Salt：2 字节，最高位置 1（RFC 2548 要求）。用随机数并强制置最高位。
        byte[] salt = RandomNumberGenerator.GetBytes(2);
        salt[0] |= 0x80;

        byte[] secretBytes = Encoding.UTF8.GetBytes(sharedSecret);
        var ciphertext = new byte[paddedLength];

        byte[] b1 = MD5.HashData(secretBytes.Concat(requestAuthenticator.ToArray()).Concat(salt).ToArray());
        for (int i = 0; i < paddedLength; i += Length)
        {
            int blockSize = Math.Min(Length, paddedLength - i);
            for (int j = 0; j < blockSize; j++)
            {
                ciphertext[i + j] = (byte)(plaintext[i + j] ^ b1[j]);
            }
            byte[] cipherBlock = ciphertext.AsSpan(i, blockSize).ToArray();
            b1 = MD5.HashData(secretBytes.Concat(cipherBlock).ToArray());
        }

        // Salt(2) + 密文。
        var result = new byte[2 + ciphertext.Length];
        salt.CopyTo(result, 0);
        ciphertext.CopyTo(result, 2);
        return result;
    }
}
