using System.Text;
using AlphaId.Radius.Authentication;

namespace AlphaId.Radius.Eap;

/// <summary>
/// PEAP（Protected EAP）会话状态机，驱动 PEAP 的多轮认证流程。
/// </summary>
/// <remarks>
/// <para>
/// PEAP 建立一条 TLS 隧道，内层承载 EAP-MSCHAPv2 认证。由于 RADIUS 基于 UDP 无连接，
/// PEAP 的 TLS 握手需要多轮 EAP 消息往返，因此必须在服务端维护会话状态。
/// </para>
/// <para>流程：</para>
/// <code>
///   Identity（EAP-Identity 请求） → 客户端回用户名
///     → PeapVersion（PEAP 版本协商） → 客户端回版本
///     → TlsHandshake（TLS 握手，可能多轮分片）
///     → InnerIdentity（隧道内 EAP-Identity）
///     → InnerMsChapV2（隧道内 EAP-MSCHAPv2 挑战）
///     → AwaitingInnerVerification → Success / Failure
/// </code>
/// </remarks>
public sealed class PeapStateMachine
{
    private readonly IPeapTlsHandler _tlsHandler;
    private byte _currentIdentifier;
    private byte _lastSentIdentifier;

    public PeapStateMachine(IPeapTlsHandler tlsHandler)
    {
        _tlsHandler = tlsHandler;
    }

    /// <summary>
    /// 当前状态。
    /// </summary>
    public PeapState State { get; private set; } = PeapState.Identity;

    /// <summary>
    /// 下一个 EAP-Request 将使用的标识符（发送后自动递增）。
    /// </summary>
    public byte CurrentIdentifier => _currentIdentifier;

    /// <summary>
    /// 会话中获知的用户名。
    /// </summary>
    public string? UserName { get; private set; }

    /// <summary>
    /// 内层 MS-CHAPv2 挑战（16 字节，用于校验客户端响应）。
    /// </summary>
    public byte[]? InnerMsChapChallenge { get; private set; }

    /// <summary>
    /// 内层 MS-CHAPv2 响应（50 字节，由客户端提交）。
    /// </summary>
    public byte[]? InnerMsChap2Response { get; private set; }

    /// <summary>
    /// 处理一个 EAP 响应，推进状态机，返回需要发回客户端的 EAP 消息。
    /// </summary>
    /// <param name="eapResponse">客户端发来的 EAP 响应（完整 EAP 报文）。</param>
    /// <returns>需要发回的 EAP 报文；若为 null 表示会话已进入待验证状态，等待上层完成校验。</returns>
    public byte[]? ProcessResponse(ReadOnlySpan<byte> eapResponse)
    {
        EapMessage.Header header = EapMessage.ParseHeader(eapResponse);
        if (header.Code != EapMessage.CodeResponse || header.Length < 5)
            return EapMessage.Build(EapMessage.CodeFailure, header.Identifier);

        // 校验标识符：客户端必须回显服务器上一轮发出的请求标识符。
        if (header.Identifier != _lastSentIdentifier)
            return EapMessage.Build(EapMessage.CodeFailure, header.Identifier);

        byte eapType = eapResponse[4];
        ReadOnlySpan<byte> data = eapResponse.Slice(5, header.Length - 5);

        switch (State)
        {
            case PeapState.Identity:
                if (eapType != EapMessage.TypeIdentity)
                    return EapMessage.Build(EapMessage.CodeFailure, header.Identifier);

                UserName = Encoding.UTF8.GetString(data);
                State = PeapState.PeapVersion;
                return EapMessage.Build(EapMessage.CodeRequest, NextIdentifier(), [EapMessage.TypePeap, 0x00]);

            case PeapState.PeapVersion:
                if (eapType != EapMessage.TypePeap)
                    return EapMessage.Build(EapMessage.CodeFailure, header.Identifier);

                State = PeapState.TlsHandshake;
                byte[] firstHandshake = _tlsHandler.StartHandshake();
                return WrapPeapRequest(NextIdentifier(), firstHandshake);

            case PeapState.TlsHandshake:
                if (eapType != EapMessage.TypePeap)
                    return EapMessage.Build(EapMessage.CodeFailure, header.Identifier);

                // PEAP 响应报文：Type(1) + Flags(1) + TLS data。剥离 Flags 字节后才是纯 TLS 握手数据。
                byte[]? nextHandshake = _tlsHandler.ProcessHandshake(data.Slice(1));
                if (_tlsHandler.IsHandshakeComplete)
                {
                    State = PeapState.InnerIdentity;
                    byte[] innerIdentity = EapMessage.Build(EapMessage.CodeRequest, NextIdentifier(), [EapMessage.TypeIdentity]);
                    _tlsHandler.WriteInner(innerIdentity);

                    // 握手完成这一轮，ProcessHandshake 返回的收尾密文（如服务器 Finished）必须一并发回，
                    // 否则客户端 SslStream 收不到服务器 Finished，无法完成握手、解密后续内层应用数据。
                    byte[] trailing = _tlsHandler.DrainServerOutput();
                    if (nextHandshake.Length > 0)
                    {
                        var combined = new byte[nextHandshake.Length + trailing.Length];
                        nextHandshake.CopyTo(combined, 0);
                        trailing.CopyTo(combined, nextHandshake.Length);
                        return WrapPeapRequest(_lastSentIdentifier, combined);
                    }
                    return WrapPeapRequest(_lastSentIdentifier, trailing);
                }
                return WrapPeapRequest(NextIdentifier(), nextHandshake);

            case PeapState.InnerIdentity:
                byte[] inner = _tlsHandler.ReadInner(data.Slice(1));
                if (inner.Length < 5 || inner[4] != EapMessage.TypeIdentity)
                    return EapMessage.Build(EapMessage.CodeFailure, header.Identifier);

                // 内层用户名（通常与外部一致）。
                InnerMsChapChallenge = MsChapV2Support.GenerateChallenge();
                State = PeapState.InnerMsChapV2;
                byte innerMsChapId = NextIdentifier();
                byte[] innerChallenge = MsChapV2Support.BuildInnerChallenge(innerMsChapId, InnerMsChapChallenge);
                _tlsHandler.WriteInner(innerChallenge);
                return WrapPeapRequest(_lastSentIdentifier, _tlsHandler.DrainServerOutput());

            case PeapState.InnerMsChapV2:
                byte[] innerResponse = _tlsHandler.ReadInner(data.Slice(1));
                if (innerResponse.Length >= 5 && innerResponse[4] == EapMessage.TypeMsChapV2)
                {
                    InnerMsChap2Response = MsChapV2Support.ExtractResponse(innerResponse);
                    State = PeapState.AwaitingInnerVerification;
                }
                else
                {
                    State = PeapState.Failure;
                }
                // 交由上层完成校验后调用 CompleteInnerAuthentication。
                return null;

            default:
                return null;
        }
    }

    /// <summary>
    /// 在完成内层 MS-CHAPv2 校验后，由上层调用以结束会话。
    /// </summary>
    /// <param name="success">内层认证是否成功。</param>
    /// <returns>最终 EAP 消息（EAP-Success 或 EAP-Failure）。</returns>
    public byte[] CompleteInnerAuthentication(bool success)
    {
        _tlsHandler.SetInnerAuthenticationResult(success);
        State = success ? PeapState.Success : PeapState.Failure;
        // EAP-Success/Failure 在隧道外明文发送。
        return EapMessage.Build(success ? EapMessage.CodeSuccess : EapMessage.CodeFailure, 0);
    }

    /// <summary>
    /// 启动 PEAP 会话，返回首个 EAP-Request/Identity 消息。
    /// </summary>
    public byte[] Start()
    {
        State = PeapState.Identity;
        return EapMessage.Build(EapMessage.CodeRequest, NextIdentifier(), [EapMessage.TypeIdentity]);
    }

    /// <summary>
    /// 返回当前标识符作为本次请求的标识符，并记录它（供下一轮校验回显）、推进到下一个。
    /// </summary>
    private byte NextIdentifier()
    {
        byte id = _currentIdentifier;
        _lastSentIdentifier = id;
        _currentIdentifier = (byte)((_currentIdentifier + 1) & 0xFF);
        return id;
    }

    private static byte[] WrapPeapRequest(byte requestId, byte[] payload)
    {
        // EAP-Request/PEAP：code + id + length + type(PEAP) + flags + TLS 数据。
        var result = new byte[6 + payload.Length];
        result[0] = EapMessage.CodeRequest;
        result[1] = requestId;
        int length = result.Length;
        result[2] = (byte)(length >> 8);
        result[3] = (byte)(length & 0xFF);
        result[4] = EapMessage.TypePeap;
        result[5] = 0x00; // flags：无分片。
        payload.CopyTo(result, 6);
        return result;
    }
}

/// <summary>
/// PEAP 会话状态。
/// </summary>
public enum PeapState
{
    /// <summary>等待客户端返回身份。</summary>
    Identity,

    /// <summary>PEAP 版本协商。</summary>
    PeapVersion,

    /// <summary>TLS 握手阶段。</summary>
    TlsHandshake,

    /// <summary>隧道内 EAP-Identity 阶段。</summary>
    InnerIdentity,

    /// <summary>隧道内 EAP-MSCHAPv2 阶段。</summary>
    InnerMsChapV2,

    /// <summary>等待内层认证校验结果。</summary>
    AwaitingInnerVerification,

    /// <summary>认证成功。</summary>
    Success,

    /// <summary>认证失败。</summary>
    Failure,
}

/// <summary>
/// PEAP TLS 隧道处理器抽象。隔离 TLS 实现的复杂性，便于替换（SslStream / 第三方库）。
/// </summary>
/// <remarks>
/// TLS 隧道是双向加密通道。服务器产生的明文（内层 EAP）经加密后放入待发送队列（DrainServerOutput 取出），
/// 客户端发来的密文经解密后得到明文（ReadInner 取出）。TLS 握手阶段则通过
/// <see cref="StartHandshake"/> / <see cref="ProcessHandshake"/> 交换握手数据。
/// </remarks>
public interface IPeapTlsHandler
{
    /// <summary>启动 TLS 握手阶段。返回 TLS Start 信号（空负载）提示客户端先发 ClientHello；实现也可能直接返回首个握手消息。</summary>
    byte[] StartHandshake();

    /// <summary>处理客户端握手消息，返回下一个握手消息（若完成则可能为空）。</summary>
    byte[] ProcessHandshake(ReadOnlySpan<byte> data);

    /// <summary>TLS 握手是否已完成。</summary>
    bool IsHandshakeComplete { get; }

    /// <summary>向隧道内写入明文（加密后进入待发送队列）。</summary>
    void WriteInner(byte[] plaintext);

    /// <summary>从隧道读取明文（解密客户端发来的密文）。</summary>
    byte[] ReadInner(ReadOnlySpan<byte> ciphertext);

    /// <summary>取出服务器侧待发送的密文（供发回客户端）。</summary>
    byte[] DrainServerOutput();

    /// <summary>设置内层认证结果（影响隧道关闭时的 EAP 结果）。</summary>
    void SetInnerAuthenticationResult(bool success);
}

/// <summary>
/// MS-CHAPv2 内层认证的辅助方法。
/// </summary>
internal static class MsChapV2Support
{
    /// <summary>
    /// 生成 16 字节 MS-CHAPv2 认证器挑战。
    /// </summary>
    public static byte[] GenerateChallenge()
    {
        var challenge = new byte[16];
        System.Security.Cryptography.RandomNumberGenerator.Fill(challenge);
        return challenge;
    }

    /// <summary>
    /// 构建隧道内 EAP-MSCHAPv2 挑战请求。
    /// </summary>
    public static byte[] BuildInnerChallenge(byte identifier, byte[] challenge)
    {
        // EAP-MSCHAPv2 挑战：type(1) + opcode(1=Challenge) + id(1) + length(2) + value-size(1) + challenge(16)。
        var result = new byte[6 + challenge.Length];
        int offset = 0;
        result[offset++] = EapMessage.TypeMsChapV2;
        result[offset++] = 0x01; // OpCode = Challenge
        result[offset++] = identifier;
        result[offset++] = 0x00; // MS-CHAPv2 length 高字节
        result[offset++] = (byte)(1 + challenge.Length); // 低字节
        result[offset++] = (byte)challenge.Length; // Value-Size
        challenge.CopyTo(result, offset);
        return EapMessage.Build(EapMessage.CodeRequest, identifier, result);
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
    /// 故这里用独立的 MSCHAPv2-ID 字段补齐 Ident，与 Value 拼成 50 字节，供 <see cref="MsChapV2.ParseResponse"/> 统一解析。
    /// </para>
    /// </remarks>
    public static byte[] ExtractResponse(byte[] innerResponse)
    {
        const int eapHeaderLen = 4;      // Code + Identifier + Length(2)
        const int msChapHeaderLen = 5;   // Type + OpCode + MSCHAPv2-ID + MS-Length(2)
        const int valueSizeLen = 1;
        int headerLen = eapHeaderLen + msChapHeaderLen + valueSizeLen; // = 10

        if (innerResponse.Length < headerLen + 49)
            throw new EapFormatException("内层 MS-CHAPv2 响应长度不足。");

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
