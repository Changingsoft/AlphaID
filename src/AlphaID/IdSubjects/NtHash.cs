using System.Text;

namespace IdSubjects;

/// <summary>
/// 提供 NT 哈希（NT-Hash）的派生能力。
/// </summary>
/// <remarks>
/// NT 哈希是 Windows NT 系列用于存储与校验密码的哈希，也被 MS-CHAP / MS-CHAPv2 / NTLM 认证所使用。
/// 其定义如下：
/// <code>NT-Hash = MD4(UTF-16LE(password))</code>
/// 其中密码以 UTF-16 小端字节序编码，不包含任何终止符。结果以十六进制小写字符串表示。
/// .NET 未内置 MD4 算法，因此在此提供一份完整的 MD4 实现（RFC 1320）。
/// </remarks>
public static class NtHash
{
    /// <summary>
    /// 计算指定密码的 NT 哈希。
    /// </summary>
    /// <param name="password">明文密码。</param>
    /// <returns>十六进制小写字符串表示的 NT 哈希。</returns>
    public static string Compute(string password)
    {
        ArgumentNullException.ThrowIfNull(password);

        byte[] bytes = Encoding.Unicode.GetBytes(password); // UTF-16LE
        byte[] digest = Md4.ComputeHash(bytes);
        return Convert.ToHexString(digest).ToLowerInvariant();
    }

    /// <summary>
    /// 计算指定密码的 NT 哈希，返回 16 字节的原始哈希值。
    /// </summary>
    /// <param name="password">明文密码。</param>
    /// <returns>16 字节的 NT 哈希。</returns>
    public static byte[] ComputeBytes(string password)
    {
        ArgumentNullException.ThrowIfNull(password);

        byte[] bytes = Encoding.Unicode.GetBytes(password); // UTF-16LE
        return Md4.ComputeHash(bytes);
    }

    /// <summary>
    /// 将十六进制字符串表示的 NT 哈希解析为 16 字节原始值。
    /// </summary>
    /// <param name="ntHash">十六进制字符串（如 <c>8846f7eaee8fb117ad06bdd830b7586c</c>）。</param>
    /// <returns>16 字节原始哈希。</returns>
    public static byte[] Parse(string ntHash)
    {
        ArgumentNullException.ThrowIfNull(ntHash);
        if (ntHash.Length != 32)
            throw new ArgumentException("NT 哈希必须为 32 位十六进制字符串。", nameof(ntHash));

        return Convert.FromHexString(ntHash);
    }

    /// <summary>
    /// 对任意字节序列计算 MD4 哈希（RFC 1320）。
    /// </summary>
    /// <remarks>
    /// 供 MS-CHAPv2 的「哈希后的 NT 哈希」（MD4(NT-Hash)）等派生场景使用。
    /// </remarks>
    /// <param name="data">输入字节。</param>
    /// <returns>16 字节 MD4 摘要。</returns>
    public static byte[] ComputeBytesRaw(ReadOnlySpan<byte> data)
    {
        return Md4.ComputeHash(data.ToArray());
    }

    /// <summary>
    /// RFC 1320 所定义的 MD4 消息摘要算法。
    /// </summary>
    private static class Md4
    {
        public static byte[] ComputeHash(byte[] input)
        {
            uint[] state =
            [
                0x67452301, // A
                0xEFCDAB89, // B
                0x98BADCFE, // C
                0x10325476, // D
            ];

            // 预处理：填充并附加长度。
            byte[] padded = Pad(input);
            int blockCount = padded.Length / 64;

            for (int i = 0; i < blockCount; i++)
            {
                uint[] x = new uint[16];
                for (int j = 0; j < 16; j++)
                {
                    int offset = i * 64 + j * 4;
                    x[j] = (uint)(padded[offset]
                                  | (padded[offset + 1] << 8)
                                  | (padded[offset + 2] << 16)
                                  | (padded[offset + 3] << 24));
                }

                uint a = state[0];
                uint b = state[1];
                uint c = state[2];
                uint d = state[3];

                // 第 1 轮。
                a = RotateLeft(a + F(b, c, d) + x[0], 3);
                d = RotateLeft(d + F(a, b, c) + x[1], 7);
                c = RotateLeft(c + F(d, a, b) + x[2], 11);
                b = RotateLeft(b + F(c, d, a) + x[3], 19);
                a = RotateLeft(a + F(b, c, d) + x[4], 3);
                d = RotateLeft(d + F(a, b, c) + x[5], 7);
                c = RotateLeft(c + F(d, a, b) + x[6], 11);
                b = RotateLeft(b + F(c, d, a) + x[7], 19);
                a = RotateLeft(a + F(b, c, d) + x[8], 3);
                d = RotateLeft(d + F(a, b, c) + x[9], 7);
                c = RotateLeft(c + F(d, a, b) + x[10], 11);
                b = RotateLeft(b + F(c, d, a) + x[11], 19);
                a = RotateLeft(a + F(b, c, d) + x[12], 3);
                d = RotateLeft(d + F(a, b, c) + x[13], 7);
                c = RotateLeft(c + F(d, a, b) + x[14], 11);
                b = RotateLeft(b + F(c, d, a) + x[15], 19);

                // 第 2 轮。
                a = RotateLeft(a + G(b, c, d) + x[0] + 0x5A827999, 3);
                d = RotateLeft(d + G(a, b, c) + x[4] + 0x5A827999, 5);
                c = RotateLeft(c + G(d, a, b) + x[8] + 0x5A827999, 9);
                b = RotateLeft(b + G(c, d, a) + x[12] + 0x5A827999, 13);
                a = RotateLeft(a + G(b, c, d) + x[1] + 0x5A827999, 3);
                d = RotateLeft(d + G(a, b, c) + x[5] + 0x5A827999, 5);
                c = RotateLeft(c + G(d, a, b) + x[9] + 0x5A827999, 9);
                b = RotateLeft(b + G(c, d, a) + x[13] + 0x5A827999, 13);
                a = RotateLeft(a + G(b, c, d) + x[2] + 0x5A827999, 3);
                d = RotateLeft(d + G(a, b, c) + x[6] + 0x5A827999, 5);
                c = RotateLeft(c + G(d, a, b) + x[10] + 0x5A827999, 9);
                b = RotateLeft(b + G(c, d, a) + x[14] + 0x5A827999, 13);
                a = RotateLeft(a + G(b, c, d) + x[3] + 0x5A827999, 3);
                d = RotateLeft(d + G(a, b, c) + x[7] + 0x5A827999, 5);
                c = RotateLeft(c + G(d, a, b) + x[11] + 0x5A827999, 9);
                b = RotateLeft(b + G(c, d, a) + x[15] + 0x5A827999, 13);

                // 第 3 轮。
                a = RotateLeft(a + H(b, c, d) + x[0] + 0x6ED9EBA1, 3);
                d = RotateLeft(d + H(a, b, c) + x[8] + 0x6ED9EBA1, 9);
                c = RotateLeft(c + H(d, a, b) + x[4] + 0x6ED9EBA1, 11);
                b = RotateLeft(b + H(c, d, a) + x[12] + 0x6ED9EBA1, 15);
                a = RotateLeft(a + H(b, c, d) + x[2] + 0x6ED9EBA1, 3);
                d = RotateLeft(d + H(a, b, c) + x[10] + 0x6ED9EBA1, 9);
                c = RotateLeft(c + H(d, a, b) + x[6] + 0x6ED9EBA1, 11);
                b = RotateLeft(b + H(c, d, a) + x[14] + 0x6ED9EBA1, 15);
                a = RotateLeft(a + H(b, c, d) + x[1] + 0x6ED9EBA1, 3);
                d = RotateLeft(d + H(a, b, c) + x[9] + 0x6ED9EBA1, 9);
                c = RotateLeft(c + H(d, a, b) + x[5] + 0x6ED9EBA1, 11);
                b = RotateLeft(b + H(c, d, a) + x[13] + 0x6ED9EBA1, 15);
                a = RotateLeft(a + H(b, c, d) + x[3] + 0x6ED9EBA1, 3);
                d = RotateLeft(d + H(a, b, c) + x[11] + 0x6ED9EBA1, 9);
                c = RotateLeft(c + H(d, a, b) + x[7] + 0x6ED9EBA1, 11);
                b = RotateLeft(b + H(c, d, a) + x[15] + 0x6ED9EBA1, 15);

                state[0] += a;
                state[1] += b;
                state[2] += c;
                state[3] += d;
            }

            byte[] result = new byte[16];
            for (int i = 0; i < 4; i++)
            {
                uint v = state[i];
                result[i * 4] = (byte)(v & 0xFF);
                result[i * 4 + 1] = (byte)((v >> 8) & 0xFF);
                result[i * 4 + 2] = (byte)((v >> 16) & 0xFF);
                result[i * 4 + 3] = (byte)((v >> 24) & 0xFF);
            }
            return result;
        }

        private static uint F(uint x, uint y, uint z) => (x & y) | (~x & z);

        private static uint G(uint x, uint y, uint z) => (x & y) | (x & z) | (y & z);

        private static uint H(uint x, uint y, uint z) => x ^ y ^ z;

        private static uint RotateLeft(uint value, int bits) => (value << bits) | (value >> (32 - bits));

        private static byte[] Pad(byte[] input)
        {
            long bitLength = (long)input.Length * 8;

            // 填充：0x80，然后补 0 直到长度 ≡ 56 (mod 64)。
            int padLength = (56 - (input.Length + 1) % 64 + 64) % 64;
            byte[] padded = new byte[input.Length + 1 + padLength + 8];
            input.CopyTo(padded, 0);
            padded[input.Length] = 0x80;

            // 以 64 位小端序附加消息位长度。
            for (int i = 0; i < 8; i++)
            {
                padded[padded.Length - 8 + i] = (byte)((bitLength >> (8 * i)) & 0xFF);
            }

            return padded;
        }
    }
}
