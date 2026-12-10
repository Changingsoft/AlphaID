using System.Security.Cryptography;
using System.Text;

namespace AlphaId.Radius;

/// <summary>
/// 提供 CHAP-Password（RFC 2865 §5.3）与 CHAP-Challenge（§5.7）的编解码与密码学原语。
/// </summary>
/// <remarks>
/// <para>
/// CHAP-Password 属性（type 3）承载 PPP CHAP 认证的响应值，仅用于 Access-Request：
/// </para>
/// <code>
///   Type(3) | Length(19) | CHAP-Ident(1) | String(16 = CHAP Response)
/// </code>
/// <para>
/// CHAP-Ident 为用户 CHAP Response 中的 Identifier；String 为 16 字节的 CHAP Response，
/// 即 <c>MD5(CHAP-Ident + Password + Challenge)</c>。挑战值取自 CHAP-Challenge 属性（type 60），
/// 若报文缺省则该挑战值为 Request Authenticator（16 字节）。
/// </para>
/// <para>
/// 说明：标准 CHAP 的验证需要服务端能够恢复明文密码（用于重算 MD5）。当前身份库仅支持
/// 单向校验与 NT-Hash，故本类聚焦协议编解码与密码学原语，完整认证器需在具备明文密码
/// 能力的场景下另行实现。
/// </para>
/// </remarks>
public static class ChapPassword
{
    /// <summary>CHAP Response 长度（字节）。</summary>
    public const int ResponseLength = 16;

    /// <summary>CHAP-Password 属性值长度：CHAP-Ident(1) + Response(16)。</summary>
    public const int AttributeValueLength = 17;

    /// <summary>
    /// 解析 CHAP-Password 属性值，拆分出 CHAP-Ident 与 CHAP Response。
    /// </summary>
    /// <param name="value">属性值（原始字节，应为 17 字节）。</param>
    /// <returns>CHAP-Ident（1 字节）与 CHAP Response（16 字节）。</returns>
    /// <exception cref="ArgumentException">属性值长度不是 17 字节。</exception>
    public static (byte Ident, byte[] Response) Parse(ReadOnlySpan<byte> value)
    {
        if (value.Length != AttributeValueLength)
            throw new ArgumentException(
                $"CHAP-Password 属性值长度应为 {AttributeValueLength} 字节，实际 {value.Length} 字节。", nameof(value));

        byte ident = value[0];
        byte[] response = value.Slice(1, ResponseLength).ToArray();
        return (ident, response);
    }

    /// <summary>
    /// 构建 CHAP-Password 属性值（CHAP-Ident + CHAP Response）。
    /// </summary>
    /// <param name="ident">CHAP 标识符（1 字节）。</param>
    /// <param name="response">16 字节 CHAP Response。</param>
    /// <returns>17 字节属性值。</returns>
    /// <exception cref="ArgumentException">response 不是 16 字节。</exception>
    public static byte[] Build(byte ident, ReadOnlySpan<byte> response)
    {
        if (response.Length != ResponseLength)
            throw new ArgumentException($"CHAP Response 长度应为 {ResponseLength} 字节，实际 {response.Length} 字节。", nameof(response));

        var value = new byte[AttributeValueLength];
        value[0] = ident;
        response.CopyTo(value.AsSpan(1));
        return value;
    }

    /// <summary>
    /// 从报文中提取 CHAP 挑战值：优先取 CHAP-Challenge 属性（type 60），
    /// 缺省则回退到 Request Authenticator（RFC 2865 §5.7）。
    /// </summary>
    public static byte[] GetChallenge(RadiusPacket request)
    {
        RadiusAttribute? chapChallenge = request.GetAttribute(RadiusAttributeType.ChapChallenge);
        return chapChallenge != null ? chapChallenge.Value : request.Authenticator;
    }

    /// <summary>
    /// 计算 CHAP Response：<c>MD5(CHAP-Ident + Password + Challenge)</c>。
    /// </summary>
    /// <param name="ident">CHAP 标识符（1 字节）。</param>
    /// <param name="password">明文密码。</param>
    /// <param name="challenge">挑战值。</param>
    /// <returns>16 字节 CHAP Response。</returns>
    public static byte[] ComputeResponse(byte ident, string password, ReadOnlySpan<byte> challenge)
    {
        byte[] passwordBytes = Encoding.UTF8.GetBytes(password);
        byte[] input = new byte[1 + passwordBytes.Length + challenge.Length];
        input[0] = ident;
        passwordBytes.CopyTo(input, 1);
        challenge.CopyTo(input.AsSpan(1 + passwordBytes.Length));
        return MD5.HashData(input);
    }

    /// <summary>
    /// 校验 CHAP Response 是否与给定明文密码匹配（常量时间比较）。
    /// </summary>
    public static bool VerifyResponse(ReadOnlySpan<byte> response,
        byte ident,
        string password,
        ReadOnlySpan<byte> challenge)
    {
        if (response.Length != ResponseLength)
            return false;

        byte[] expected = ComputeResponse(ident, password, challenge);
        return CryptographicOperations.FixedTimeEquals(response, expected);
    }
}
