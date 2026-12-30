using System.Security.Cryptography;
using System.Text;

namespace AlphaIdPlatform.Oidc;

/// <summary>
/// 结对主体标识的计算算法。
/// </summary>
public static class PairwiseSubjectIdGenerator
{
    /// <summary>
    /// 当前算法版本。
    /// </summary>
    public const string AlgorithmV1 = "v1";

    /// <summary>
    /// 非空盐的最小长度。
    /// </summary>
    public const int MinSaltLength = 16;

    private const string DomainSeparator = "AlphaID-Pairwise-v1";

    /// <summary>
    /// 按 v1 算法计算结对 <c>sub</c>。
    /// </summary>
    /// <param name="salt">客户端盐值（非空）。</param>
    /// <param name="clientId">客户端标识。</param>
    /// <param name="subjectId">本地主体标识。</param>
    /// <returns>43 个字符的 base64url（无填充）字符串。</returns>
    /// <remarks>
    /// <c>base64url(HMAC-SHA256(key = UTF8(salt), data = ASCII("AlphaID-Pairwise-v1") || 0x00 || UTF8(clientId) || 0x00 || UTF8(subjectId)))</c>。
    /// 不使用 redirect_uri 或 sector：客户端可以有多个回调地址且可修改，client_id 才是稳定的依赖方标识。
    /// </remarks>
    /// <summary>
    /// 生成一个新的随机盐（默认 32 字节，base64url 无填充，43 个字符）。
    /// </summary>
    /// <param name="byteLength">随机字节数，默认 32。</param>
    /// <returns>base64url 编码的盐值。</returns>
    public static string GenerateSalt(int byteLength = 32)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(byteLength, 1);
        byte[] bytes = RandomNumberGenerator.GetBytes(byteLength);
        return Convert.ToBase64String(bytes)
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
    }

    public static string Compute(string salt, string clientId, string subjectId)
    {
        ArgumentException.ThrowIfNullOrEmpty(salt);
        ArgumentException.ThrowIfNullOrWhiteSpace(clientId);
        ArgumentException.ThrowIfNullOrWhiteSpace(subjectId);

        byte[] prefix = Encoding.ASCII.GetBytes(DomainSeparator);
        byte[] clientBytes = Encoding.UTF8.GetBytes(clientId);
        byte[] subjectBytes = Encoding.UTF8.GetBytes(subjectId);

        byte[] data = new byte[prefix.Length + 1 + clientBytes.Length + 1 + subjectBytes.Length];
        int offset = 0;
        Buffer.BlockCopy(prefix, 0, data, offset, prefix.Length);
        offset += prefix.Length;
        data[offset++] = 0;
        Buffer.BlockCopy(clientBytes, 0, data, offset, clientBytes.Length);
        offset += clientBytes.Length;
        data[offset++] = 0;
        Buffer.BlockCopy(subjectBytes, 0, data, offset, subjectBytes.Length);

        byte[] key = Encoding.UTF8.GetBytes(salt);
        byte[] hash = HMACSHA256.HashData(key, data);
        return Convert.ToBase64String(hash)
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
    }
}
