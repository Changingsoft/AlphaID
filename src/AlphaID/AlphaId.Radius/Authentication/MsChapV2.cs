using System.Linq;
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
        // RFC 2759 §8.5：ChallengeResponse 用的是 PasswordHash（即 NT 哈希本身，16 字节）
        // 零填充到 21 字节，而非 MD4(NT 哈希)（后者是 PasswordHashHash，仅用于 AuthenticatorResponse）。
        byte[] key21 = PadTo21(ntPasswordHash);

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

        // 第一次 SHA1：PasswordHashHash || NTResponse || Magic1 → Digest。
        byte[] digestInput = new byte[passwordHashHash.Length + ntResponse.Length + Magic1.Length];
        passwordHashHash.CopyTo(digestInput, 0);
        ntResponse.CopyTo(digestInput.AsSpan(passwordHashHash.Length));
        Magic1.CopyTo(digestInput, passwordHashHash.Length + ntResponse.Length);
        byte[] digest = SHA1.HashData(digestInput);

        // 第二次 SHA1：Digest || Challenge(8) || Magic2 → Digest（RFC 2759 §8.7）。
        byte[] secondInput = new byte[digest.Length + challenge.Length + Magic2.Length];
        digest.CopyTo(secondInput, 0);
        challenge.CopyTo(secondInput, digest.Length);
        Magic2.CopyTo(secondInput, digest.Length + challenge.Length);
        byte[] finalDigest = SHA1.HashData(secondInput);

        // 编码为 "S=" + 40 位大写十六进制 ASCII（20 字节 finalDigest 的 hex 编码）。
        return Encoding.ASCII.GetBytes("S=" + Convert.ToHexString(finalDigest));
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
    /// 构建隧道内 EAP-MSCHAPv2 成功请求（OpCode=3 Success）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// PEAP 内层 MS-CHAPv2 校验通过后，服务器必须先在内层发送 Success 请求（OpCode=3），
    /// 携带 <c>S=&lt;AuthenticatorResponse&gt;</c> 认证器响应，向客户端证明服务器身份，
    /// 客户端校验 <c>S=</c> 值后回 Ack（OpCode=4）。wpa_supplicant 若收不到这一步，
    /// 不会输出 <c>EAP-MSCHAPV2: Authentication succeeded</c>，而会把整次认证判为失败。
    /// </para>
    /// <para>报文布局：Type(26) + OpCode(3) + MSCHAPv2-ID(1) + MS-Length(2) + 消息文本 "S=..."。</para>
    /// </remarks>
    /// <param name="identifier">EAP 标识符（MSCHAPv2-ID 字段复用该值）。</param>
    /// <param name="authenticatorResponse">42 字节认证器响应（认证器响应的返回值）。</param>
    public static byte[] BuildInnerSuccess(byte identifier, ReadOnlySpan<byte> authenticatorResponse)
    {
        // "S=" + 40 字节十六进制大写（42 字节响应去掉首 2 字节 "S=" 魔数后 40 字节）。
        // AuthenticatorResponse 返回的已是 "S=" 开头的 42 字节（"S=" + 40 字节十六进制 ASCII）。
        // 但内层 Success 报文需再次以 "S=" 开头：直接用响应中 "S=" 之后的 40 字节 ASCII 拼装。
        ReadOnlySpan<byte> hex = authenticatorResponse.Length == 42
            ? authenticatorResponse.Slice(2, 40)
            : authenticatorResponse;

        var payload = new byte[5 + 2 + hex.Length]; // Type + OpCode + Id + Len(2) + "S=" + hex
        int offset = 0;
        payload[offset++] = Eap.EapMessage.TypeMsChapV2;
        payload[offset++] = 0x03; // OpCode = Success
        payload[offset++] = identifier;
        int msLength = 1 + 2 + hex.Length; // Value-Size 不计入，MS-Length = OpCode 之后的长度（含 Id+Len+Value）
        payload[offset++] = 0x00;
        payload[offset++] = (byte)msLength;
        payload[offset++] = 0x53; // 'S'
        payload[offset++] = 0x3D; // '='
        hex.CopyTo(payload.AsSpan(offset));
        return Eap.EapMessage.Build(Eap.EapMessage.CodeRequest, identifier, payload);
    }

    /// <summary>
    /// 构建隧道内 EAP-TLV 扩展方法的 Result-TLV（Success）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// PEAP 内层 MS-CHAPv2 Success/Ack 完成后，服务器必须再发一条 EAP-TLV 扩展方法报文，
    /// 内含 Result-TLV（Status=Success）。wpa_supplicant 据此输出
    /// <c>EAP-TLV: TLV Result - Success - EAP-TLV/Phase2 Completed</c> 并结束 Phase 2。
    /// 这是 PEAPv0/v1 共有的收尾要求（[MS-PEAP] §3.3.7.3），缺失会致认证被客户端判为失败。
    /// </para>
    /// <para>
    /// 本实现仅发送 Result-TLV（不含 Crypto-Binding TLV）。wpa_supplicant 默认 crypto-binding
    /// 策略为 optional（<c>crypto_binding=1</c>），对端收到不带 Crypto-Binding TLV 的
    /// Result-TLV 时仍可接受。
    /// </para>
    /// </remarks>
    /// <param name="identifier">EAP 标识符。</param>
    public static byte[] BuildTlvResultSuccess(byte identifier)
    {
        // EAP-TLV 扩展方法（RFC 4851 / [MS-PEAP] §2.2.8）：
        //   Type=0x21(EAP-TLV) + Status字段
        // Result-TLV：Mandatory(0x80) | Reserved(0) | Type=3(Result) 长度=2 状态=Success(1)。
        // 单条 TLV：TLV-Type(0x8003) + Length(2) + Status(1=Success)。
        byte[] payload =
        [
            0x21,             // EAP-TLV 扩展方法类型
            0x80, 0x03,       // Result-TLV：M 位(0x80) + Type=3
            0x00, 0x02,       // Length = 2
            0x00, 0x01,       // Status = 1 (Success)
        ];
        return Eap.EapMessage.Build(Eap.EapMessage.CodeRequest, identifier, payload);
    }

    // ---- MS-MPPE 会话密钥派生（RFC 3079） ----
    // 用于 WPA/WPA2-Enterprise：EAP 认证成功后，NAS 与客户端需用 MS-CHAPv2 派生出的会话密钥
    // 生成 PMK。服务器在 Access-Accept 中通过 MS-MPPE-Send-Key / MS-MPPE-Recv-Key（RFC 2548）
    // 下发这两个密钥。缺失时即便 EAP 认证通过，最终 WPA 握手也会失败（客户端报「连接失败」）。

    /// <summary>RFC 3079 §3.4 的 Magic1：「This is the MPPE Master Key」（27 字节，用于 GetMasterKey）。</summary>
    private static readonly byte[] MppeMagic1 = Encoding.ASCII.GetBytes("This is the MPPE Master Key");

    /// <summary>RFC 3079 §3.3 的 Magic2：「On the client side, this is the send key; on the server side, it is the receive key.」（84 字节）。</summary>
    private static readonly byte[] MppeMagic2 = Encoding.ASCII.GetBytes(
        "On the client side, this is the send key; on the server side, it is the receive key.");

    /// <summary>RFC 3079 §3.3 的 Magic3：「On the client side, this is the receive key; on the server side, it is the send key.」（84 字节）。</summary>
    private static readonly byte[] MppeMagic3 = Encoding.ASCII.GetBytes(
        "On the client side, this is the receive key; on the server side, it is the send key.");

    /// <summary>RFC 3079 §3.3 的 SHSpad1（40 字节全 0x00）。</summary>
    private static readonly byte[] ShsPad1 = new byte[40];

    /// <summary>RFC 3079 §3.3 的 SHSpad2（40 字节全 0xF2）。</summary>
    private static readonly byte[] ShsPad2 = Enumerable.Repeat((byte)0xF2, 40).ToArray();

    /// <summary>
    /// 由 MS-CHAPv2 派生 MasterKey（RFC 3079 §3.4）。
    /// </summary>
    /// <remarks>
    /// MasterKey = SHA1( PasswordHashHash(16) ‖ NT-Response(24) ‖ Magic1(27) ) 的前 16 字节。
    /// 其中 PasswordHashHash = MD4(NT-Hash)，NT-Response 为完整的 24 字节（非前 16 字节）。
    /// </remarks>
    /// <param name="ntPasswordHash">用户的 NT 密码哈希（16 字节）。</param>
    /// <param name="ntResponse">客户端提交的 24 字节 NT-Response。</param>
    /// <returns>16 字节 MasterKey。</returns>
    public static byte[] GetMasterKey(ReadOnlySpan<byte> ntPasswordHash, ReadOnlySpan<byte> ntResponse)
    {
        byte[] passwordHashHash = HashNtPasswordHash(ntPasswordHash);
        byte[] input = new byte[passwordHashHash.Length + ntResponse.Length + MppeMagic1.Length];
        passwordHashHash.CopyTo(input, 0);
        ntResponse.CopyTo(input.AsSpan(passwordHashHash.Length));
        MppeMagic1.CopyTo(input, passwordHashHash.Length + ntResponse.Length);
        return SHA1.HashData(input).AsSpan(0, 16).ToArray();
    }

    /// <summary>
    /// 由 MasterKey 派生发送/接收密钥的 StartKey（RFC 3079 §3.3 的 GetAsymmetricStartKey 前半）。
    /// </summary>
    /// <remarks>
    /// StartKey = SHA1( MasterKey(16) ‖ SHSpad1(40) ‖ Magic(84) ‖ SHSpad2(40) ) 的前 16 字节。
    /// 发送侧用 Magic2，接收侧用 Magic3（服务器视角：发送给客户端的密钥用 Magic2 派生的 Send-Key）。
    /// </remarks>
    /// <param name="masterKey">16 字节 MasterKey。</param>
    /// <param name="magic">Magic2 或 Magic3。</param>
    /// <returns>16 字节 StartKey。</returns>
    private static byte[] GetStartKey(ReadOnlySpan<byte> masterKey, ReadOnlySpan<byte> magic)
    {
        byte[] input = new byte[masterKey.Length + ShsPad1.Length + magic.Length + ShsPad2.Length];
        int offset = 0;
        masterKey.CopyTo(input);
        offset += masterKey.Length;
        ShsPad1.CopyTo(input, offset);
        offset += ShsPad1.Length;
        magic.CopyTo(input.AsSpan(offset));
        offset += magic.Length;
        ShsPad2.CopyTo(input, offset);
        return SHA1.HashData(input).AsSpan(0, 16).ToArray();
    }

    /// <summary>
    /// 由 StartKey 迭代派生 32 字节会话密钥（RFC 3079 §3.3 的 GetNewKeyFromSHA）。
    /// </summary>
    /// <remarks>
    /// 每次迭代 SHA1( StartKey(16) ‖ SHSpad1(40) ‖ 当前中间值 ‖ SHSpad2(40) ) 取前 16 字节，
    /// 迭代两次拼接成 32 字节（128 位密钥 + 128 位密钥，MPPE 需要的完整会话密钥）。
    /// </remarks>
    /// <param name="startKey">16 字节 StartKey。</param>
    /// <returns>32 字节会话密钥。</returns>
    private static byte[] GetSessionKey(ReadOnlySpan<byte> startKey)
    {
        var result = new byte[32];
        ReadOnlySpan<byte> current = startKey;
        for (int i = 0; i < 2; i++)
        {
            byte[] input = new byte[startKey.Length + ShsPad1.Length + current.Length + ShsPad2.Length];
            int offset = 0;
            startKey.CopyTo(input);
            offset += startKey.Length;
            ShsPad1.CopyTo(input, offset);
            offset += ShsPad1.Length;
            current.CopyTo(input.AsSpan(offset));
            offset += current.Length;
            ShsPad2.CopyTo(input, offset);
            byte[] digest = SHA1.HashData(input);
            current = digest.AsSpan(0, 16);
            current.CopyTo(result.AsSpan(i * 16));
        }
        return result;
    }

    /// <summary>
    /// 由 MS-CHAPv2 派生 MS-MPPE 的发送与接收密钥（各 32 字节，RFC 3079 §3.3 + RFC 2548）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 仅适用于 <b>MS-CHAPv2 单轮认证</b>（非 PEAP/TTLS 内层）。PEAP 的 MS-MPPE 密钥必须改用
    /// <see cref="MskDerivation"/>（来自外层 TLS 的 MSK，RFC 5216），本方法不适用。
    /// </para>
    /// <para>
    /// 服务器（authenticator）视角（RFC 3079 §3.3 GetAsymmetricStartKey）：
    /// Send-Key（IsSend=TRUE, IsServer=TRUE）用 Magic3，Recv-Key（IsSend=FALSE, IsServer=TRUE）用 Magic2。
    /// </para>
    /// </remarks>
    /// <param name="ntPasswordHash">用户的 NT 密码哈希（16 字节）。</param>
    /// <param name="ntResponse">客户端提交的 24 字节 NT-Response。</param>
    /// <returns>（SendKey, RecvKey），各 32 字节。</returns>
    public static (byte[] SendKey, byte[] RecvKey) DeriveMppeKeys(ReadOnlySpan<byte> ntPasswordHash, ReadOnlySpan<byte> ntResponse)
    {
        byte[] masterKey = GetMasterKey(ntPasswordHash, ntResponse);
        // 服务器视角：Send 用 Magic3，Recv 用 Magic2（RFC 3079 §3.3）。
        byte[] sendKey = GetSessionKey(GetStartKey(masterKey, MppeMagic3));
        byte[] recvKey = GetSessionKey(GetStartKey(masterKey, MppeMagic2));
        return (sendKey, recvKey);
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

        // 内层 EAP-MSCHAPv2 的 Value 布局（RFC 2759 附录 A）与 RADIUS 单轮 Ms-Chap2-Response
        // （RFC 2548）不同：前者 Flags 在末尾，后者 Flags 紧跟 Ident 之后。这里把内层 Value 的
        // 各字段（PeerChallenge + Reserved + NTResponse + Flags）重排为 ParseResponse 期望的标准
        // 50 字节 Ms-Chap2-Response：Ident + Flags + PeerChallenge + Reserved + NTResponse。
        ReadOnlySpan<byte> peerChallenge = value.Slice(0, PeerChallengeLength);   // 16
        ReadOnlySpan<byte> reserved = value.Slice(16, 8);                          // 8
        ReadOnlySpan<byte> ntResponse = value.Slice(24, NtResponseLength);         // 24
        byte flags = value[48];                                                   // 1（末尾）

        var response = new byte[1 + 1 + PeerChallengeLength + 8 + NtResponseLength]; // 50
        response[0] = ident;
        response[1] = flags;
        peerChallenge.CopyTo(response.AsSpan(2));
        reserved.CopyTo(response.AsSpan(2 + PeerChallengeLength));
        ntResponse.CopyTo(response.AsSpan(2 + PeerChallengeLength + 8));
        return response;
    }
}
