using System.Security.Cryptography;
using System.Text;
using IdSubjects;

namespace AlphaId.Radius.Authentication;

/// <summary>
/// 提供 MS-CHAPv2 认证所需的密码学原语（RFC 2759）。
/// </summary>
public static class MsChapV2
{
    /// <summary>MS-CHAPv2 挑战长度（字节）。</summary>
    public const int ChallengeLength = 16;

    /// <summary>MS-CHAPv2 响应长度（字节）：Ident(1) + Flags(1) + PeerChallenge(16) + Reserved(8) + NTResponse(24)。</summary>
    public const int ResponseLength = 50;

    /// <summary>对等挑战（Peer-Challenge）长度（字节）。</summary>
    public const int PeerChallengeLength = 16;

    /// <summary>NT-Response 长度（字节）。</summary>
    public const int NtResponseLength = 24;

    /// <summary>
    /// 解析 50 字节的标准 Ms-Chap2-Response（RFC 2548 Vendor-Type 25），
    /// 拆分出 Peer-Challenge 与 NT-Response。
    /// </summary>
    /// <remarks>
    /// 该结构同时用于 RADIUS 单轮 MS-CHAPv2 的 Ms-Chap2-Response 属性，
    /// 以及 EAP-MSCHAPv2 内层（隧道内）的响应值，保证两处解析一致、避免偏移漂移。
    /// 布局：Ident[0] + Flags[1] + PeerChallenge[2..17] + Reserved[18..25] + NTResponse[26..49]。
    /// </remarks>
    /// <exception cref="ArgumentException">响应长度不是 50 字节。</exception>
    public static (byte[] PeerChallenge, byte[] NtResponse) ParseResponse(ReadOnlySpan<byte> response)
    {
        if (response.Length != ResponseLength)
            throw new ArgumentException($"Ms-Chap2-Response 长度应为 {ResponseLength} 字节，实际 {response.Length} 字节。", nameof(response));

        byte[] peerChallenge = response.Slice(2, PeerChallengeLength).ToArray();
        byte[] ntResponse = response.Slice(26, NtResponseLength).ToArray();
        return (peerChallenge, ntResponse);
    }

    /// <summary>
    /// 由明文密码派生 NT 密码哈希：NT-Hash = MD4(UTF-16LE(password))。
    /// </summary>
    /// <remarks>
    /// 直接复用 <see cref="NtHash.ComputeBytes"/>，保证与 Alpha ID 身份库中持久化的 NT 哈希一致。
    /// </remarks>
    public static byte[] NtPasswordHash(string password) => NtHash.ComputeBytes(password);

    /// <summary>
    /// 由 NT 密码哈希派生「哈希后的 NT 密码哈希」：MD4(NT-Hash)。
    /// </summary>
    public static byte[] HashNtPasswordHash(ReadOnlySpan<byte> ntPasswordHash)
    {
        return NtHash.ComputeBytesRaw(ntPasswordHash);
    }

    /// <summary>
    /// 生成 MS-CHAPv2 挑战响应。
    /// </summary>
    /// <param name="authenticatorChallenge">16 字节认证器挑战（服务器下发）。</param>
    /// <param name="peerChallenge">16 字节对等挑战（客户端随机生成）。</param>
    /// <param name="userName">用户名。</param>
    /// <param name="password">明文密码。</param>
    /// <returns>24 字节响应。</returns>
    public static byte[] ChallengeResponse(ReadOnlySpan<byte> authenticatorChallenge,
        ReadOnlySpan<byte> peerChallenge,
        string userName,
        string password)
    {
        byte[] ntPasswordHash = NtPasswordHash(password);
        return ChallengeResponse(authenticatorChallenge, peerChallenge, userName, ntPasswordHash);
    }

    /// <summary>
    /// 使用已知的 NT 密码哈希生成 MS-CHAPv2 挑战响应。
    /// </summary>
    /// <param name="authenticatorChallenge">16 字节认证器挑战。</param>
    /// <param name="peerChallenge">16 字节对等挑战。</param>
    /// <param name="userName">用户名。</param>
    /// <param name="ntPasswordHash">NT 密码哈希（16 字节）。</param>
    /// <returns>24 字节响应。</returns>
    public static byte[] ChallengeResponse(ReadOnlySpan<byte> authenticatorChallenge,
        ReadOnlySpan<byte> peerChallenge,
        string userName,
        ReadOnlySpan<byte> ntPasswordHash)
    {
        byte[] challenge = ChallengeHash(peerChallenge, authenticatorChallenge, userName);
        byte[] passwordHashHash = HashNtPasswordHash(ntPasswordHash);
        byte[] key21 = PadTo21(passwordHashHash);

        // 用 3 个 7 字节密钥对 8 字节挑战做 DES 加密，得到 24 字节响应。
        var response = new byte[24];
        DesEncrypt(challenge, key21.AsSpan(0, 7), response.AsSpan(0, 8));
        DesEncrypt(challenge, key21.AsSpan(7, 7), response.AsSpan(8, 8));
        DesEncrypt(challenge, key21.AsSpan(14, 7), response.AsSpan(16, 8));
        return response;
    }

    /// <summary>
    /// 校验 MS-CHAPv2 响应是否与给定的 NT 密码哈希匹配。
    /// </summary>
    public static bool VerifyResponse(ReadOnlySpan<byte> response,
        ReadOnlySpan<byte> authenticatorChallenge,
        ReadOnlySpan<byte> peerChallenge,
        string userName,
        ReadOnlySpan<byte> ntPasswordHash)
    {
        if (response.Length != 24)
            return false;

        byte[] expected = ChallengeResponse(authenticatorChallenge, peerChallenge, userName, ntPasswordHash);
        return CryptographicOperations.FixedTimeEquals(response, expected);
    }

    /// <summary>
    /// 生成 MS-CHAPv2 认证器响应（Authenticator Response），用于服务器向客户端证明身份。
    /// </summary>
    public static byte[] AuthenticatorResponse(string password,
        ReadOnlySpan<byte> ntResponse,
        ReadOnlySpan<byte> peerChallenge,
        ReadOnlySpan<byte> authenticatorChallenge,
        string userName)
    {
        byte[] ntPasswordHash = NtPasswordHash(password);
        return AuthenticatorResponse(ntPasswordHash, ntResponse, peerChallenge, authenticatorChallenge, userName);
    }

    /// <summary>
    /// 使用 NT 密码哈希生成 MS-CHAPv2 认证器响应。
    /// </summary>
    public static byte[] AuthenticatorResponse(ReadOnlySpan<byte> ntPasswordHash,
        ReadOnlySpan<byte> ntResponse,
        ReadOnlySpan<byte> peerChallenge,
        ReadOnlySpan<byte> authenticatorChallenge,
        string userName)
    {
        byte[] passwordHashHash = HashNtPasswordHash(ntPasswordHash);
        byte[] challenge = ChallengeHash(peerChallenge, authenticatorChallenge, userName);

        byte[] digestInput = new byte[passwordHashHash.Length + ntResponse.Length + Magic1.Length];
        passwordHashHash.CopyTo(digestInput, 0);
        ntResponse.CopyTo(digestInput.AsSpan(passwordHashHash.Length));
        Magic1.CopyTo(digestInput, passwordHashHash.Length + ntResponse.Length);
        byte[] digest = SHA1.HashData(digestInput);

        byte[] challengeWithMagic2 = new byte[challenge.Length + Magic2.Length];
        challenge.CopyTo(challengeWithMagic2, 0);
        Magic2.CopyTo(challengeWithMagic2, challenge.Length);
        byte[] challengeHash = SHA1.HashData(challengeWithMagic2);
        byte[] challengeKey21 = PadTo21(challengeHash);

        // 首 2 字节 Magic 头（固定 "S="），随后 40 字节 DES 密文，末尾填充 0。
        var response = new byte[42];
        response[0] = 0x53; // 'S'
        response[1] = 0x3D; // '='
        DesEncrypt(digest, challengeKey21.AsSpan(0, 7), response.AsSpan(2, 8));
        DesEncrypt(digest, challengeKey21.AsSpan(7, 7), response.AsSpan(10, 8));
        DesEncrypt(digest, challengeKey21.AsSpan(14, 7), response.AsSpan(18, 8));
        return response;
    }

    /// <summary>
    /// 将 16 字节（或 20 字节）哈希扩展为 21 字节 DES 密钥（末尾补零）。
    /// </summary>
    private static byte[] PadTo21(ReadOnlySpan<byte> hash)
    {
        var result = new byte[21];
        hash.CopyTo(result);
        return result;
    }

    /// <summary>MS-CHAPv2 Magic 常量 1（RFC 2759 §8.1）。</summary>
    private static readonly byte[] Magic1 =
    [
        0x4D, 0x61, 0x67, 0x69, 0x63, 0x20, 0x73, 0x65, 0x72, 0x76, 0x65, 0x72, 0x20, 0x74, 0x6F,
        0x20, 0x63, 0x6C, 0x69, 0x65, 0x6E, 0x74, 0x20, 0x73, 0x69, 0x67, 0x6E, 0x69, 0x6E, 0x67,
        0x20, 0x63, 0x6F, 0x6E, 0x73, 0x74, 0x61, 0x6E, 0x74,
    ];

    /// <summary>MS-CHAPv2 Magic 常量 2（RFC 2759 §8.1）。</summary>
    private static readonly byte[] Magic2 =
    [
        0x50, 0x61, 0x64, 0x20, 0x74, 0x6F, 0x20, 0x6D, 0x61, 0x6B, 0x65, 0x20, 0x69, 0x74, 0x20, 0x64,
        0x6F, 0x20, 0x6D, 0x6F, 0x72, 0x65, 0x20, 0x74, 0x68, 0x61, 0x6E, 0x20, 0x6F, 0x6E, 0x65, 0x20,
        0x69, 0x74, 0x65, 0x72, 0x61, 0x74, 0x69, 0x6F, 0x6E,
    ];

    /// <summary>
    /// 8 字节挑战哈希：SHA1(PeerChallenge + AuthenticatorChallenge + UserName)。
    /// </summary>
    private static byte[] ChallengeHash(ReadOnlySpan<byte> peerChallenge,
        ReadOnlySpan<byte> authenticatorChallenge,
        string userName)
    {
        byte[] userNameBytes = Encoding.ASCII.GetBytes(userName);
        byte[] input = new byte[peerChallenge.Length + authenticatorChallenge.Length + userNameBytes.Length];
        peerChallenge.CopyTo(input);
        authenticatorChallenge.CopyTo(input.AsSpan(peerChallenge.Length));
        userNameBytes.CopyTo(input, peerChallenge.Length + authenticatorChallenge.Length);
        byte[] hash = SHA1.HashData(input);
        return hash.AsSpan(0, 8).ToArray();
    }

    /// <summary>
    /// 使用 7 字节密钥对 8 字节输入做 DES 加密（转换为 8 字节密钥后）。
    /// </summary>
    private static void DesEncrypt(ReadOnlySpan<byte> input, ReadOnlySpan<byte> key7, Span<byte> output)
    {
        // 将 7 字节密钥扩展为 8 字节 DES 密钥（每 7 位补 1 位奇偶校验）。
        byte[] key8 = new byte[8];
        key8[0] = key7[0];
        key8[1] = (byte)((key7[0] << 7) | (key7[1] >> 1));
        key8[2] = (byte)((key7[1] << 6) | (key7[2] >> 2));
        key8[3] = (byte)((key7[2] << 5) | (key7[3] >> 3));
        key8[4] = (byte)((key7[3] << 4) | (key7[4] >> 4));
        key8[5] = (byte)((key7[4] << 3) | (key7[5] >> 5));
        key8[6] = (byte)((key7[5] << 2) | (key7[6] >> 6));
        key8[7] = (byte)(key7[6] << 1);

        using var des = DES.Create();
        des.Key = key8;
        des.IV = new byte[8];
        des.Mode = CipherMode.ECB;
        des.Padding = PaddingMode.None;

        using var encryptor = des.CreateEncryptor();
        byte[] encrypted = encryptor.TransformFinalBlock(input.ToArray(), 0, 8);
        encrypted.CopyTo(output);
    }

    // ---- 以下为 EAP-MSCHAPv2（隧道内，RFC 2759 附录 A）的报文构造与解析辅助 ----
    // 由 PeapStateMachine 原 MsChapV2Support 迁移而来，与上面的 RADIUS 单轮 Ms-Chap2-Response
    // 共用同一套 ParseResponse / VerifyResponse / AuthenticatorResponse，避免协议布局两处维护。

    /// <summary>
    /// 生成 16 字节 MS-CHAPv2 认证器挑战。
    /// </summary>
    public static byte[] GenerateChallenge()
    {
        var challenge = new byte[ChallengeLength];
        RandomNumberGenerator.Fill(challenge);
        return challenge;
    }

    /// <summary>
    /// 构建隧道内 EAP-MSCHAPv2 挑战请求。
    /// </summary>
    /// <param name="identifier">EAP 标识符（MSCHAPv2-ID 字段复用该值）。</param>
    /// <param name="challenge">16 字节认证器挑战。</param>
    public static byte[] BuildInnerChallenge(byte identifier, byte[] challenge)
    {
        // EAP-MSCHAPv2 挑战：type(1) + opcode(1=Challenge) + id(1) + length(2) + value-size(1) + challenge(16)。
        var payload = new byte[6 + challenge.Length];
        int offset = 0;
        payload[offset++] = Eap.EapMessage.TypeMsChapV2;
        payload[offset++] = 0x01; // OpCode = Challenge
        payload[offset++] = identifier;
        payload[offset++] = 0x00; // MS-CHAPv2 length 高字节
        payload[offset++] = (byte)(1 + challenge.Length); // 低字节
        payload[offset++] = (byte)challenge.Length; // Value-Size
        challenge.CopyTo(payload, offset);
        return Eap.EapMessage.Build(Eap.EapMessage.CodeRequest, identifier, payload);
    }

    /// <summary>
    /// 从隧道内 EAP-MSCHAPv2 响应中提取 50 字节的标准 Ms-Chap2-Response（与 RADIUS 单轮侧对齐）。
    /// </summary>
    /// <remarks>
    /// <para>内层 EAP-MSCHAPv2 响应报文布局（RFC 2759 附录 A，隧道内）：</para>
    /// <code>
    ///   Code(1) + Identifier(1) + Length(2)
    ///   + Type(1=26) + OpCode(1=2 Response) + MSCHAPv2-ID(1) + MS-Length(2) + Value-Size(1) + Value(49)
    /// </code>
    /// <para>
    /// 其中 Value = Flags(1) + Peer-Challenge(16) + Reserved(8) + NT-Response(24) = 49 字节（不含 Ident）。
    /// 标准 Ms-Chap2-Response 属性（RFC 2548）则是 Ident(1) + Flags(1) + PeerChallenge(16) + Reserved(8) + NTResponse(24) = 50 字节。
    /// 故这里用独立的 MSCHAPv2-ID 字段补齐 Ident，与 Value 拼成 50 字节，供 <see cref="ParseResponse"/> 统一解析。
    /// </para>
    /// </remarks>
    /// <exception cref="Eap.EapFormatException">响应长度不足。</exception>
    public static byte[] ExtractResponse(byte[] innerResponse)
    {
        const int eapHeaderLen = 4;      // Code + Identifier + Length(2)
        const int msChapHeaderLen = 5;   // Type + OpCode + MSCHAPv2-ID + MS-Length(2)
        const int valueSizeLen = 1;
        int headerLen = eapHeaderLen + msChapHeaderLen + valueSizeLen; // = 10

        if (innerResponse.Length < headerLen + 49)
            throw new Eap.EapFormatException("内层 MS-CHAPv2 响应长度不足。");

        // Ident 取自 MSCHAPv2-ID 字段（eapHeaderLen + 2），Value(49) 紧随其后。
        byte ident = innerResponse[eapHeaderLen + 2];
        ReadOnlySpan<byte> value = innerResponse.AsSpan(headerLen, 49);

        // 组装标准 50 字节 Ms-Chap2-Response：Ident + Value。
        var response = new byte[49 + 1];
        response[0] = ident;
        value.CopyTo(response.AsSpan(1));
        return response;
    }
}
