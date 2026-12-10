using AlphaId.Radius.Authentication;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System.Text;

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
    /// <summary>PEAP flags 字节中版本号的位掩码（低 3 位，与 wpa_supplicant 的
    /// <c>EAP_TLS_VERSION_MASK = 0x07</c> 一致）。</summary>
    /// <remarks>
    /// PEAP flags 字节布局（RFC 2716 / [MS-PEAP] §2.2.2）：高 3 位为
    /// L(0x80)/M(0x40)/S(0x20) 标志，低 3 位承载版本号（Ver 字段，实际占低 2 位，
    /// 第 3 位保留）。wpa_supplicant 用 <c>EAP_TLS_VERSION_MASK = 0x07</c> 提取版本。
    /// </remarks>
    private const byte PeapVersionMask = 0x07;

    /// <summary>PEAP flags 字节中的 S 位（PEAP Start，0x20）。</summary>
    /// <remarks>
    /// 服务器首个 PEAP 报文（版本协商/PEAP Start）必须置 S 位，否则 wpa_supplicant
    /// 不会进入 <c>EAP_TLS_FLAGS_START</c> 分支、不会执行版本协商与降级，而会保持
    /// 其默认版本（v1）直接回 ClientHello，导致与仅支持 v0 的服务器协商失败。
    /// </remarks>
    private const byte PeapFlagStart = 0x20;

    /// <summary>服务器支持的 PEAP 版本（仅 v0）。</summary>
    private const byte PeapVersionV0 = 0x00;

    private readonly IPeapTlsHandler _tlsHandler;
    private readonly ILogger _logger;
    private byte _currentIdentifier;
    private byte _lastSentIdentifier;

    /// <summary>
    /// 是否已发出过 EAP-Request。用于区分「客户端主动发起的首包」与「回显服务器请求的后续轮」：
    /// 首包时服务器尚未发出任何请求，客户端（supplicant）的起始标识符可为任意值（Cisco 2960 等
    /// 设备透传的首个 EAP-Response/Identity 常为 id=1 而非 0），此时不应按「回显」语义校验，
    /// 而应接受该 id 并将其作为会话基准；一旦发出过请求，后续响应才必须回显上一轮请求的 id。
    /// </summary>
    private bool _requestSent;

    public PeapStateMachine(IPeapTlsHandler tlsHandler, ILogger? logger = null)
    {
        _tlsHandler = tlsHandler;
        _logger = logger ?? NullLogger.Instance;
    }

    /// <summary>
    /// 当前状态。
    /// </summary>
    public PeapState State { get; private set; } = PeapState.Identity;

    /// <summary>
    /// 握手完成后导出 TLS 主会话密钥（MSK，RFC 5216，64 字节）。
    /// 仅握手完成后可调用；TLS 实现不支持导出时返回 null。
    /// </summary>
    public byte[]? GetMsk() => _tlsHandler.GetMsk();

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
    public async Task<byte[]?> ProcessResponseAsync(byte[] eapResponse)
    {
        EapMessage.Header header = EapMessage.ParseHeader(eapResponse);
        if (header.Code != EapMessage.CodeResponse || header.Length < 5)
        {
            _logger.LogWarning(
                "PEAP 状态机（{State}）收到非法 EAP 报文（Code={Code}，Length={Length}），回 EAP-Failure",
                State, header.Code, header.Length);
            return EapMessage.Build(EapMessage.CodeFailure, header.Identifier);
        }

        // 校验标识符：已发出过请求时，客户端必须回显服务器上一轮发出的请求标识符。
        // 首包（服务器尚未发出请求，_requestSent == false）则接受任意 id 并记录为会话基准，
        // 以适配客户端主动发起 EAP（Cisco 2960 等场景）时起始 id 非 0 的情况。
        if (_requestSent)
        {
            if (header.Identifier != _lastSentIdentifier)
            {
                _logger.LogWarning(
                    "PEAP 状态机（{State}）EAP 标识符不匹配：收到 {Received}，期望 {Expected}，回 EAP-Failure",
                    State, header.Identifier, _lastSentIdentifier);
                return EapMessage.Build(EapMessage.CodeFailure, header.Identifier);
            }
        }
        else
        {
            // 首包：以客户端发来的 id 作为会话基准，后续请求在此基础上递增。
            _logger.LogDebug(
                "PEAP 状态机（{State}）首包接受客户端起始标识符 {Received} 作为会话基准",
                State, header.Identifier);
            _lastSentIdentifier = header.Identifier;
            _currentIdentifier = (byte)((header.Identifier + 1) & 0xFF);
            _requestSent = true;
        }

        byte eapType = eapResponse[4];
        byte[] data = eapResponse.AsSpan(5, header.Length - 5).ToArray();

        switch (State)
        {
            case PeapState.Identity:
                if (eapType != EapMessage.TypeIdentity)
                {
                    _logger.LogWarning("PEAP Identity 阶段收到非 Identity 类型（Type={EapType}），回 EAP-Failure", eapType);
                    return EapMessage.Build(EapMessage.CodeFailure, header.Identifier);
                }

                UserName = Encoding.UTF8.GetString(data);
                State = PeapState.PeapVersion;
                // PEAP Start 报文：flags = S 位(0x20) | 版本 v0。S 位是 PEAP Start 的标记，
                // wpa_supplicant 据此进入版本协商分支并回显/降级版本（见 PeapFlagStart 注释）。
                return EapMessage.Build(EapMessage.CodeRequest, NextIdentifier(),
                    [EapMessage.TypePeap, PeapFlagStart | PeapVersionV0]);

            case PeapState.PeapVersion:
                if (eapType != EapMessage.TypePeap)
                {
                    _logger.LogWarning("PEAP 版本协商阶段收到非 PEAP 类型（Type={EapType}），回 EAP-Failure", eapType);
                    return EapMessage.Build(EapMessage.CodeFailure, header.Identifier);
                }

                // PEAP 版本协商（RFC 2716 草案 §1.2 / [MS-PEAP] §3.1.5.3）：
                // 服务器首个 PEAP 请求的版本为 v0，客户端回应其偏好版本。版本号编码在
                // PEAP flags 字节的低 2 位（本实现的 L/M/S 标志占用高 3 位 0x80/0x40/0x20）。
                // 服务器仅支持 v0；客户端提出更高版本时，按规范必须终止会话（EAP-Failure）。
                if (data.Length == 0)
                {
                    _logger.LogWarning("PEAP 版本协商阶段收到空数据，回 EAP-Failure");
                    return EapMessage.Build(EapMessage.CodeFailure, header.Identifier);
                }

                byte clientVersion = (byte)(data[0] & PeapVersionMask);
                if (clientVersion != PeapVersionV0)
                {
                    _logger.LogWarning("PEAP 客户端要求版本 v{ClientVersion}，服务器仅支持 v0，回 EAP-Failure", clientVersion);
                    State = PeapState.Failure;
                    return EapMessage.Build(EapMessage.CodeFailure, header.Identifier);
                }

                State = PeapState.TlsHandshake;
                // wpa_supplicant 在版本协商响应里会直接携带 TLS ClientHello（data[1..]），
                // 而非先回纯版本、再等服务器的 TLS Start。因此这里若已带握手数据，
                // 直接喂给 TLS handler 继续握手；否则（如简化测试驱动只回版本）回空 TLS Start 请求。
                if (data.Length > 1)
                    return ProcessTlsHandshake(data.AsSpan(1));

                byte[] firstHandshake = _tlsHandler.StartHandshake();
                return WrapPeapRequest(NextIdentifier(), firstHandshake);

            case PeapState.TlsHandshake:
                if (eapType != EapMessage.TypePeap)
                {
                    _logger.LogWarning("PEAP TLS 握手阶段收到非 PEAP 类型（Type={EapType}），回 EAP-Failure", eapType);
                    return EapMessage.Build(EapMessage.CodeFailure, header.Identifier);
                }

                // PEAP 响应报文：Type(1) + Flags(1) + TLS data。剥离 Flags 字节后才是纯 TLS 握手数据。
                return ProcessTlsHandshake(data.AsSpan(1));

            case PeapState.HandshakeCompleteAwaitingAck:
                // 客户端校验服务器 Finished 后回的「空确认」（draft-kamath-pppext-peapv0-00 附录 A）：
                // 一条明文的 EAP-Response/PEAP，flags=0、无 TLS 负载（未加密），标志隧道建立、结束 Phase 1。
                // 服务器据此进入 Phase 2，发出内层 EAP-Identity 请求。
                if (eapType != EapMessage.TypePeap)
                {
                    _logger.LogWarning("PEAP 握手完成确认阶段收到非 PEAP 类型（Type={EapType}），回 EAP-Failure", eapType);
                    return EapMessage.Build(EapMessage.CodeFailure, header.Identifier);
                }

                // 空确认是明文、不含 TLS 密文，无需喂给 SslStream；直接进入 Phase 2。
                State = PeapState.InnerIdentity;
                byte[] innerIdentityRequest = EapMessage.Build(EapMessage.CodeRequest, NextIdentifier(), [EapMessage.TypeIdentity]);
                _tlsHandler.WriteInner(CompressInnerEap(innerIdentityRequest));
                byte[] serverInnerCipher = _tlsHandler.DrainServerOutput();
                return WrapPeapRequest(_lastSentIdentifier, serverInnerCipher);

            case PeapState.InnerIdentity:
                byte[] inner = _tlsHandler.ReadInner(data.AsSpan(1));
                // MS-PEAP §3.1.5.6：内层 EAP 报文被「压缩」——移除 Code/Identifier/Length 三个字段，
                // 直接以 Type 字段开头（wpa_supplicant 即如此）。这里解压还原成完整 EAP 报文，
                // Code=Response、Identifier=外层标识符、Length=明文长度+4，供下游统一按完整格式解析。
                byte[] innerFull = DecompressInnerEap(inner, header.Identifier);
                if (innerFull.Length < 5 || innerFull[4] != EapMessage.TypeIdentity)
                {
                    _logger.LogWarning("PEAP 内层 Identity 阶段收到非法数据（长度={Length}），回 EAP-Failure", innerFull.Length);
                    return EapMessage.Build(EapMessage.CodeFailure, header.Identifier);
                }

                // 内层用户名（通常与外部一致）。
                InnerMsChapChallenge = MsChapV2.GenerateChallenge();
                State = PeapState.InnerMsChapV2;
                byte innerMsChapId = NextIdentifier();
                byte[] innerChallenge = MsChapV2.BuildInnerChallenge(innerMsChapId, InnerMsChapChallenge);
                _tlsHandler.WriteInner(CompressInnerEap(innerChallenge));
                return WrapPeapRequest(_lastSentIdentifier, _tlsHandler.DrainServerOutput());

            case PeapState.InnerMsChapV2:
                byte[] innerResponse = _tlsHandler.ReadInner(data.AsSpan(1));
                byte[] innerResponseFull = DecompressInnerEap(innerResponse, header.Identifier);
                if (innerResponseFull.Length >= 5 && innerResponseFull[4] == EapMessage.TypeMsChapV2)
                {
                    InnerMsChap2Response = MsChapV2.ExtractResponse(innerResponseFull);
                    State = PeapState.AwaitingInnerVerification;
                }
                else
                {
                    _logger.LogWarning("PEAP 内层 MS-CHAPv2 阶段收到非法响应（长度={Length}），转 Failure", innerResponseFull.Length);
                    State = PeapState.Failure;
                }
                // 交由上层完成校验后调用 CompleteInnerAuthentication。
                return null;

            case PeapState.AwaitingMsChapAck:
                // 服务器已发内层 MS-CHAPv2 Success（OpCode=3，含 S=），客户端回的是
                // MS-CHAPv2 Success Response（OpCode=3，回显 Success，无 S=），而非 Ack（OpCode=4）。
                // Ack（OpCode=4）仅在认证失败且服务器要求确认（E=0）时才出现。wpa_supplicant 在
                // 校验 S= 通过后即回 Success Response，随后期待服务器发 EAP-TLV Result-TLV。
                byte[] ackInner = _tlsHandler.ReadInner(data.AsSpan(1));
                byte[] ackFull = DecompressInnerEap(ackInner, header.Identifier);
                if (ackFull.Length < 6 || ackFull[4] != EapMessage.TypeMsChapV2 || ackFull[5] != 0x03)
                {
                    _logger.LogWarning("PEAP 内层 MS-CHAPv2 等待 Success Response 阶段收到非法响应（长度={Length}，OpCode={OpCode}），转 Failure",
                        ackFull.Length, ackFull.Length >= 6 ? ackFull[5] : (byte)0);
                    State = PeapState.Failure;
                    return EapMessage.Build(EapMessage.CodeFailure, header.Identifier);
                }

                byte tlvId = NextIdentifier();
                byte[] tlvResult = MsChapV2.BuildTlvResultSuccess(tlvId);
                _tlsHandler.WriteInner(CompressInnerEap(tlvResult));
                State = PeapState.AwaitingTlvConfirmation;
                return WrapPeapRequest(_lastSentIdentifier, _tlsHandler.DrainServerOutput());

            case PeapState.AwaitingTlvConfirmation:
                // 服务器已发 EAP-TLV Result-TLV（Success），客户端回应后即可结束会话。
                // wpa_supplicant 会回一条 EAP-TLV（Result-TLV=Success 或 Crypto-Binding Response）。
                // 此处消费客户端的内层响应（无论内容），随后由上层发外层 EAP-Success。
                byte[] tlvAckInner = _tlsHandler.ReadInner(data.AsSpan(1));
                DecompressInnerEap(tlvAckInner, header.Identifier);
                State = PeapState.Success;
                // 返回 null 表示内层认证已成功，由上层发出外层 EAP-Success（Access-Accept）。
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
    /// 内层 MS-CHAPv2 校验通过后，由上层调用：在内层隧道发送 MS-CHAPv2 Success 请求（含
    /// <c>S=&lt;AuthenticatorResponse&gt;</c>），进入等待客户端 Ack 的状态。
    /// </summary>
    /// <remarks>
    /// <para>
    /// wpa_supplicant 要求内层 MS-CHAPv2 成功后服务器先发 Success（OpCode=3）并携带认证器响应，
    /// 客户端校验 <c>S=</c> 后回 Ack（OpCode=4），之后服务器再发 EAP-TLV Result-TLV 收尾。
    /// 若跳过这一步直接发外层 EAP-Success，客户端会判整次认证失败。
    /// </para>
    /// </remarks>
    /// <param name="ntPasswordHash">用户的 NT 密码哈希（16 字节），用于生成认证器响应。</param>
    /// <returns>需发回客户端的 PEAP 报文（加密的内层 Success）。</returns>
    public byte[] BeginInnerSuccess(byte[] ntPasswordHash)
    {
        if (State != PeapState.AwaitingInnerVerification)
            throw new InvalidOperationException($"当前状态 {State} 不允许发送内层 MS-CHAPv2 Success。");

        byte[]? challenge = InnerMsChapChallenge;
        byte[]? response = InnerMsChap2Response;
        string? userName = UserName;
        if (challenge == null || response == null || userName == null)
        {
            State = PeapState.Failure;
            return EapMessage.Build(EapMessage.CodeFailure, 0);
        }

        // 复用公共解析，取出 PeerChallenge 与 NTResponse。
        (byte[] peerChallenge, byte[] ntResponse) = MsChapV2.ParseResponse(response);
        byte[] authenticatorResponse = MsChapV2.AuthenticatorResponse(
            ntPasswordHash, ntResponse, peerChallenge, challenge, userName);

        byte innerMsChapId = NextIdentifier();
        byte[] innerSuccess = MsChapV2.BuildInnerSuccess(innerMsChapId, authenticatorResponse);
        _tlsHandler.WriteInner(CompressInnerEap(innerSuccess));
        State = PeapState.AwaitingMsChapAck;
        return WrapPeapRequest(_lastSentIdentifier, _tlsHandler.DrainServerOutput());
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
    /// 创建一个空的 EAP-Request/PEAP 报文（flags=0，无 TLS 数据），作为分片接收方的 ACK，
    /// 提示对端继续发送下一片（RFC 2716 §3.2）。会正确推进标识符，保证下一片回显的
    /// identifier 与状态机记录一致。
    /// </summary>
    public byte[] CreateFragmentAck()
    {
        return WrapPeapRequest(NextIdentifier(), []);
    }

    /// <summary>
    /// 处理一段 TLS 握手数据（已剥离 PEAP 的 Flags 字节），推进 TLS 握手并返回需发回的 PEAP 报文。
    /// </summary>
    /// <param name="tlsData">客户端发来的纯 TLS 握手数据。</param>
    /// <returns>需发回客户端的 EAP-Request/PEAP 报文。</returns>
    private byte[] ProcessTlsHandshake(ReadOnlySpan<byte> tlsData)
    {
        byte[] nextHandshake = _tlsHandler.ProcessHandshake(tlsData);
        if (_tlsHandler.IsHandshakeComplete)
        {
            // PEAP 标准时序：握手完成这一轮只发服务器 CCS+Finished，不附带内层数据。
            // 客户端收到后校验 Finished，回一条空响应（进入 HandshakeCompleteAwaitingAck），
            // 服务器下一轮才发内层 Identity 请求。若在此把内层数据与 Finished 打包发出，
            // wpa_supplicant 无法完成密钥切换，随后加密内层响应状态错乱 → 服务器解密失败。
            State = PeapState.HandshakeCompleteAwaitingAck;
            return WrapPeapRequest(_lastSentIdentifier, nextHandshake);
        }
        return WrapPeapRequest(NextIdentifier(), nextHandshake);
    }

    /// <summary>
    /// 返回当前标识符作为本次请求的标识符，并记录它（供下一轮校验回显）、推进到下一个。
    /// </summary>
    private byte NextIdentifier()
    {
        byte id = _currentIdentifier;
        _lastSentIdentifier = id;
        _currentIdentifier = (byte)((_currentIdentifier + 1) & 0xFF);
        _requestSent = true;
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

    /// <summary>
    /// 解压 PEAP 内层 EAP 报文（MS-PEAP §3.1.5.6）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// PEAP 在隧道内传输内层 EAP 报文时，会「压缩」——移除 Code/Identifier/Length 三个字段，
    /// 直接以 Type 字段开头（除 EAP-TLV/Capabilities/SoH 外一律如此）。wpa_supplicant 发出的内层
    /// Identity 响应即 `<c>01 6C 69 75 62 65 69</c>（Type=Identity + "liubei"）`，而非完整 EAP 头。
    /// </para>
    /// <para>
    /// 解压时，Code 与 Identifier 用外层 EAP 报文的对应值，Length 设为「内层明文长度 + 4」，
    /// 从而还原成完整 EAP 报文，供下游统一按 <c>[4]=Type</c> 的完整格式解析。
    /// </para>
    /// </remarks>
    /// <param name="innerPlaintext">隧道内解密出的内层明文（Type 开头）。</param>
    /// <param name="outerIdentifier">外层 EAP 报文的 Identifier。</param>
    /// <returns>还原后的完整 EAP 报文（Code + Identifier + Length + 原明文）。</returns>
    private static byte[] DecompressInnerEap(byte[] innerPlaintext, byte outerIdentifier)
    {
        if (innerPlaintext.Length == 0)
            return [];

        int fullLength = innerPlaintext.Length + 4;
        var full = new byte[fullLength];
        full[0] = EapMessage.CodeResponse;   // 内层响应 Code 恒为 Response。
        full[1] = outerIdentifier;           // Identifier 用外层值（MS-PEAP §3.1.5.6）。
        full[2] = (byte)(fullLength >> 8);   // Length 高字节。
        full[3] = (byte)(fullLength & 0xFF); // Length 低字节。
        innerPlaintext.CopyTo(full, 4);
        return full;
    }

    /// <summary>
    /// 将完整格式的内层 EAP 报文压缩成 MS-PEAP 格式（§3.1.5.6）：
    /// 移除 Code/Identifier/Length 三个字段，仅保留 Type 及后续 payload。
    /// </summary>
    /// <param name="fullEap">完整格式报文（Code + Identifier + Length + Type + payload）。</param>
    /// <returns>压缩后的内层报文（Type 开头）。</returns>
    private static byte[] CompressInnerEap(byte[] fullEap)
    {
        if (fullEap.Length < 4)
            return fullEap;
        return fullEap[4..];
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

    /// <summary>服务器 Finished 已发出，等待客户端空确认（PEAP 第二阶段开始信号）。</summary>
    /// <remarks>
    /// PEAP 标准时序（对齐 FreeRADIUS/wpa_supplicant）：服务器发完 Finished 后，客户端会先回一条
    /// 空响应（EAP-Response/PEAP，无 TLS 负载）确认已校验 Finished，服务器收到后才开始内层 EAP。
    /// 若跳过此步骤、把服务器 Finished 与第一条内层应用数据打包在同一条 EAP 报文发出，wpa_supplicant
    /// 无法完成密钥切换/序列号复位，随后加密内层响应时状态错乱，导致服务器解密失败（0x80090330）。
    /// </remarks>
    HandshakeCompleteAwaitingAck,

    /// <summary>隧道内 EAP-Identity 阶段。</summary>
    InnerIdentity,

    /// <summary>隧道内 EAP-MSCHAPv2 阶段。</summary>
    InnerMsChapV2,

    /// <summary>等待内层认证校验结果。</summary>
    AwaitingInnerVerification,

    /// <summary>服务器已发内层 MS-CHAPv2 Success，等待客户端 Ack（OpCode=4）。</summary>
    AwaitingMsChapAck,

    /// <summary>服务器已发内层 EAP-TLV Result-TLV（Success），等待客户端确认。</summary>
    AwaitingTlvConfirmation,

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

    /// <summary>
    /// 握手完成后导出 TLS 主会话密钥（MSK，RFC 5216 的 64 字节 Key_Material 前 64 字节）。
    /// 供上层在 Access-Accept 中下发 MS-MPPE-Send/Recv-Key（802.1X 的 PMK 来源）。
    /// 仅握手完成后可调用；实现若不支持导出则返回 null。
    /// </summary>
    byte[]? GetMsk();
}
