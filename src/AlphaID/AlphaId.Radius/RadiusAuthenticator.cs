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
    /// 使用共享密钥加密用户密码（RFC 2865 User-Password 属性）。
    /// </summary>
    /// <param name="password">明文密码。</param>
    /// <param name="sharedSecret">共享密钥。</param>
    /// <param name="requestAuthenticator">请求认证器。</param>
    public static byte[] EncryptPassword(string password, string sharedSecret, ReadOnlySpan<byte> requestAuthenticator)
    {
        byte[] passwordBytes = Encoding.UTF8.GetBytes(password);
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
