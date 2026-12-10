using System.Security.Cryptography;
using System.Text;

namespace AlphaId.Radius.Authentication;

/// <summary>
/// 派生 PEAP 认证的主会话密钥（MSK，RFC 5216 §3.3 的 Key_Material）。
/// </summary>
/// <remarks>
/// <para>
/// PEAP（以及 EAP-TLS）认证成功后，802.1X 的 PMK 由 TLS 会话导出，而非内层认证方法
/// （如 MS-CHAPv2）的密钥。RFC 5216 §3.3 规定：
/// </para>
/// <code>
///   Key_Material = TLS-PRF-128(master_secret, "client EAP encryption", client.random || server.random)
/// </code>
/// <para>
/// 其中 TLS-PRF-128 表示输出 128 字节的 TLS 伪随机函数（TLS 1.2 用 P_SHA256），seed 的拼接顺序
/// 是 <c>client.random || server.random</c>（与 TLS 1.2 标准的 <c>server.random || client.random</c>
/// 不同，RFC 5216 明确采用前者）。前 64 字节的 Key_Material 用于派生 MS-MPPE 密钥：
/// </para>
/// <list type="bullet">
///   <item>服务器（authenticator）视角：MS-MPPE-Recv-Key = 前 32 字节，MS-MPPE-Send-Key = 后 32 字节。</item>
///   <item>客户端（peer）视角与之相反（[MS-PEAP] §3.1.5.7）。</item>
/// </list>
/// </remarks>
public static class MskDerivation
{
    /// <summary>RFC 5216 的 label 字符串。</summary>
    private static readonly byte[] ClientEapEncryptionLabel = Encoding.ASCII.GetBytes("client EAP encryption");

    /// <summary>
    /// 由 TLS 主密钥与双方随机数派生 128 字节的 Key_Material（RFC 5216 §3.3）。
    /// </summary>
    /// <param name="masterSecret">TLS 主密钥（48 字节，TLS 1.2）。</param>
    /// <param name="clientRandom">客户端随机数（32 字节，ClientHello.random）。</param>
    /// <param name="serverRandom">服务器随机数（32 字节，ServerHello.random）。</param>
    /// <returns>128 字节的 Key_Material。</returns>
    public static byte[] DeriveKeyMaterial(ReadOnlySpan<byte> masterSecret,
        ReadOnlySpan<byte> clientRandom,
        ReadOnlySpan<byte> serverRandom)
    {
        byte[] seed = new byte[clientRandom.Length + serverRandom.Length];
        clientRandom.CopyTo(seed);
        serverRandom.CopyTo(seed.AsSpan(clientRandom.Length));

        return TlsPrfSha256(masterSecret, ClientEapEncryptionLabel, seed, 128);
    }

    /// <summary>
    /// 从 Key_Material 中取服务器（authenticator）视角的 MS-MPPE 发送与接收密钥。
    /// </summary>
    /// <remarks>
    /// 服务器视角（[MS-PEAP] §3.1.5.7）：MS-MPPE-Recv-Key = Key_Material 前 32 字节，
    /// MS-MPPE-Send-Key = Key_Material 后 32 字节（与客户端视角相反）。
    /// </remarks>
    /// <param name="keyMaterial">128 字节 Key_Material。</param>
    /// <returns>（SendKey, RecvKey），各 32 字节。</returns>
    public static (byte[] SendKey, byte[] RecvKey) SplitServerMppeKeys(ReadOnlySpan<byte> keyMaterial)
    {
        if (keyMaterial.Length < 64)
            throw new ArgumentException("Key_Material 至少需要 64 字节。", nameof(keyMaterial));

        return (keyMaterial.Slice(32, 32).ToArray(), keyMaterial.Slice(0, 32).ToArray());
    }

    /// <summary>
    /// TLS 1.2 的伪随机函数（基于 SHA-256，RFC 5246 §5）。
    /// </summary>
    /// <remarks>
    /// <c>PRF(secret, label, seed) = P_SHA256(secret, label || seed)</c>，其中
    /// <c>P_hash(secret, seed) = HMAC(secret, A(1)||seed) || HMAC(secret, A(2)||seed) || ...</c>，
    /// <c>A(0)=seed</c>，<c>A(i)=HMAC(secret, A(i-1))</c>。
    /// </remarks>
    private static byte[] TlsPrfSha256(ReadOnlySpan<byte> secret, ReadOnlySpan<byte> label, ReadOnlySpan<byte> seed, int outputLength)
    {
        byte[] fullSeed = new byte[label.Length + seed.Length];
        label.CopyTo(fullSeed);
        seed.CopyTo(fullSeed.AsSpan(label.Length));

        var output = new byte[outputLength];
        byte[] a = fullSeed; // A(0) = seed（此处 seed 已含 label，见 P_hash 定义）
        var currentSeed = fullSeed;
        int offset = 0;

        while (offset < outputLength)
        {
            // A(i) = HMAC(secret, A(i-1))
            a = HmacSha256(secret, a);
            // HMAC(secret, A(i) || seed)
            byte[] hmacInput = new byte[a.Length + currentSeed.Length];
            a.CopyTo(hmacInput, 0);
            currentSeed.CopyTo(hmacInput, a.Length);
            byte[] chunk = HmacSha256(secret, hmacInput);

            int toCopy = Math.Min(chunk.Length, outputLength - offset);
            chunk.AsSpan(0, toCopy).CopyTo(output.AsSpan(offset));
            offset += toCopy;
        }

        return output;
    }

    private static byte[] HmacSha256(ReadOnlySpan<byte> key, ReadOnlySpan<byte> data)
        => HMACSHA256.HashData(key, data);
}
