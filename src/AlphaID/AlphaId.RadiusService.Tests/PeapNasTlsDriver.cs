using AlphaId.Radius;
using AlphaId.Radius.Authentication;
using AlphaId.Radius.Eap;
using AlphaId.RadiusService.Eap;

namespace AlphaId.RadiusService.Tests;

/// <summary>
/// 模拟 NAS（Network Access Server）的 PEAP TLS 驱动。
/// </summary>
/// <remarks>
/// <para>
/// 该驱动扮演「NAS + 无线客户端」一侧：它通过 BouncyCastle 客户端驱动 PEAP 全流程，
/// 直接对接服务端的 <see cref="EapSessionManager"/>（public），绕过真实 UDP 传输，聚焦 PEAP/TLS 协议逻辑。
/// 这是阶段 D「NAS 联调」的基石——在可控的进程内环境中复现一个真实 supplicant 的 TLS 行为。
/// </para>
/// <para>职责边界（相对服务端职责的镜像）：</para>
/// <list type="bullet">
///   <item>组装 Access-Request（含 EAP-Message / Message-Authenticator / State 回带）。</item>
///   <item>解析 Access-Challenge / Accept / Reject 响应（含 253 字节 EAP-Message 分片重组）。</item>
///   <item>客户端侧 TLS 握手（BouncyCastle 客户端），与服务端 BouncyCastle PEAP TLS handler 对握。</item>
///   <item>在隧道建立后读写内层 EAP 明文。</item>
/// </list>
/// <para>
/// 本阶段聚焦 TLS 隧道建立与内层明文可达性；内层 EAP-MSCHAPv2 响应由上层（模拟 NAS）按需填充，
/// 驱动预留 <see cref="InnerMsChap2ResponseBuilder"/> 扩展点。
/// </para>
/// </remarks>
public sealed class PeapNasTlsDriver : IDisposable
{
    private const string SharedSecret = "testing123";
    private readonly IRadiusTransport _transport;

    // 客户端 TLS 状态（BouncyCastle 客户端，与服务端同源，握手确定性收敛）。
    private BouncyCastlePeapTlsClient? _client;

    // 握手后台任务失败时捕获的异常（用于在「未能建立」校验处给出根本原因，而非笼统超时）。
    private Exception? _handshakeFailure;

    // 认证器：首个请求用随机请求认证器，后续复用。
    private byte[] _requestAuthenticator = RadiusAuthenticator.CreateRequest();

    // 会话 State 令牌（随 Access-Challenge 下发，下一轮原样带回）。
    private byte[]? _state;

    /// <summary>
    /// 当前用户名（EAP-Identity 阶段提交给服务端）。
    /// </summary>
    public string? UserName { get; set; }

    /// <summary>
    /// TLS 隧道是否已建立（客户端侧握手完成）。
    /// </summary>
    public bool IsTlsEstablished => _client?.IsHandshakeComplete == true;

    /// <summary>
    /// 内层 EAP 身份响应构造器（用于填充隧道内 EAP-Identity 的用户名）。
    /// </summary>
    public Func<string>? InnerIdentityProvider { get; set; }

    /// <summary>
    /// 内层 EAP-MSCHAPv2 响应构造器。输入为隧道内 MS-CHAPv2 挑战（EAP-MSCHAPv2 挑战报文），
    /// 输出为隧道内 EAP-MSCHAPv2 响应报文。为空时使用内置构造器（依赖 <see cref="NtHash"/>）。
    /// </summary>
    public Func<byte[], byte[]>? InnerMsChap2ResponseBuilder { get; set; }

    /// <summary>
    /// 客户端用于内层 MS-CHAPv2 响应计算的 NT 密码哈希（16 字节）。
    /// 服务端通过 <see cref="IPasswordAuthenticator.GetNtHashAsync"/> 获取同名用户的 NT-Hash 并校验，
    /// 故本值必须与服务端持有的 NT-Hash 一致，否则校验失败。
    /// </summary>
    public byte[]? NtHash { get; set; }

    /// <summary>
    /// 创建一个模拟 NAS 驱动，通过给定的传输与 RADIUS 服务端交互。
    /// </summary>
    /// <param name="transport">
    /// 传输实现。进程内验证用 <see cref="InProcessRadiusTransport"/>（直调 EapSessionManager），
    /// 真实 UDP 联调用 <see cref="UdpRadiusTransport"/>。
    /// </param>
    public PeapNasTlsDriver(IRadiusTransport transport)
    {
        _transport = transport;
    }

    /// <summary>
    /// 发起 PEAP 认证：完成 Identity → PEAP 版本 → TLS 握手，直至隧道建立。
    /// </summary>
    /// <remarks>
    /// 服务端由 <see cref="EapSessionManager.ProcessAsync"/> 逐轮驱动；驱动侧每轮构造 Access-Request，
    /// 解析 Access-Challenge，提取 EAP-Message（含分片重组），用 BouncyCastle 客户端与服务端 TLS handler 对握。
    /// </remarks>
    public async Task DriveTlsEstablishmentAsync(CancellationToken cancellationToken = default)
    {
        await DriveTlsEstablishmentAsync(onRoundCompleted: null, cancellationToken);
    }

    /// <summary>
    /// 发起 PEAP 认证：完成 Identity → PEAP 版本 → TLS 握手，直至隧道建立。
    /// </summary>
    /// <param name="onRoundCompleted">
    /// 可选回调，在 TLS 握手每一轮 <see cref="RoundTripAsync"/> 完成后调用，参数为已完成的轮次序号（从 1 开始）。
    /// 用于测试在握手过程中插入重传验证等操作。
    /// </param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <remarks>
    /// 服务端由 <see cref="EapSessionManager.ProcessAsync"/> 逐轮驱动；驱动侧每轮构造 Access-Request，
    /// 解析 Access-Challenge，提取 EAP-Message（含分片重组），用 BouncyCastle 客户端与服务端 TLS handler 对握。
    /// </remarks>
    public async Task DriveTlsEstablishmentAsync(Func<int, Task>? onRoundCompleted, CancellationToken cancellationToken = default)
    {
        // 第一轮：直接提交 EAP-Response/Identity（真实 supplicant 主动发起，标识符回显 0）。
        // 服务器据此进入 Identity 分支，下发 PEAP 版本协商请求。
        var identityResponse = EapMessage.Build(
            EapMessage.CodeResponse,
            0,
            [EapMessage.TypeIdentity, .. System.Text.Encoding.UTF8.GetBytes(UserName ?? "anonymous")]);

        byte[] eapRequest = await RoundTripAsync(identityResponse, cancellationToken);
        AssertPeapType(eapRequest);

        // PEAP 版本响应（版本 0）。
        var versionResponse = EapMessage.Build(EapMessage.CodeResponse, eapRequest[1], [EapMessage.TypePeap, 0x00]);

        // 第二轮：提交版本 → 服务端下发 TLS Start（空负载）。
        eapRequest = await RoundTripAsync(versionResponse, cancellationToken);
        AssertPeapType(eapRequest);

        // 现在启动客户端 BouncyCastle 握手，与服务端 TLS handler 多轮对握。
        await DriveTlsHandshakeAsync(eapRequest, onRoundCompleted, cancellationToken);
    }

    /// <summary>
    /// 驱动 TLS 多轮握手：客户端与服务端 BouncyCastle PEAP TLS handler 交换握手数据，直至双方完成。
    /// 握手完成后，服务端会经隧道主动下发内层 EAP-Identity 请求（密文），本方法将其喂给客户端
    /// 并读回内层明文，存入 <see cref="PendingInnerRequest"/> 供 <see cref="SendInnerResponseAsync"/> 使用。
    /// </summary>
    private async Task DriveTlsHandshakeAsync(byte[] tlsStartRequest, Func<int, Task>? onRoundCompleted, CancellationToken cancellationToken)
    {
        // 服务端已发出 TLS Start（空负载），客户端据此启动 BouncyCastle 客户端握手。
        _client = new BouncyCastlePeapTlsClient();

        // 客户端首轮产出 ClientHello，封装为 EAP-Response/PEAP 提交给服务端。
        byte[] clientHello = _client.DrainClientOutput();
        byte[] eapResponse = WrapPeapResponse(tlsStartRequest[1], clientHello);

        byte[] nextEapRequest = await RoundTripAsync(eapResponse, cancellationToken);
        AssertPeapType(nextEapRequest);

        int roundIndex = 1;
        if (onRoundCompleted != null)
            await onRoundCompleted(roundIndex);

        // 多轮：把服务端下发的密文喂给客户端，取出客户端新密文回送服务端。
        // 服务端与客户端均为 BouncyCastle 实现，握手时序确定，ProcessHandshake 会聚合服务端
        // 一批握手消息（ServerHello + Certificate + …）并返回客户端对应产出。
        //
        // 时序稳健性（针对 CI 高负载 flaky）：握手完成与否由客户端后台 Connect 任务
        // 的完成状态决定（_client.HandshakeTask），而非对 IsTlsEstablished 的空转轮询。
        // 当某轮客户端暂不产出（返回空）时，直接 await 握手任务完成（带超时），
        // 而非 Task.Delay 后盲目重试——这样既不依赖瞬态线程信号，也不会因空转耗尽轮次上限。
        var deadline = DateTime.UtcNow.AddSeconds(30);
        byte[] pendingServerData = ExtractPeapPayload(nextEapRequest);
        while (DateTime.UtcNow < deadline)
        {
            // 喂入服务端握手数据，取出客户端新产出（可能为空，若客户端在等更多服务端数据）。
            // 注意：喂入后必须清空 pendingServerData，否则服务端 Finished 会被重复喂入，
            // 破坏客户端 TLS 状态（后续应用数据解密报 decode_error）。
            byte[] clientTlsData;
            if (pendingServerData.Length > 0)
            {
                clientTlsData = _client.ProcessHandshake(pendingServerData);
                pendingServerData = [];
            }
            else
            {
                clientTlsData = [];
            }

            // 客户端已无新产出：此时握手应已进入收尾。直接等待后台握手任务完成（带超时），
            // 完成后退出循环；若等待超时但握手仍未完成，则视为失败（见循环后的校验）。
            if (clientTlsData.Length == 0)
            {
                if (IsTlsEstablished)
                    break;

                // 剩余 deadline 内阻塞等待握手任务完成，消除 Task.Delay 空转轮询。
                TimeSpan remaining = deadline - DateTime.UtcNow;
                if (remaining <= TimeSpan.Zero)
                    break;
                try
                {
                    await _client.HandshakeTask.WaitAsync(remaining, cancellationToken);
                }
                catch (TimeoutException)
                {
                    // 未在 deadline 内完成，交由循环后的校验抛「未能建立」。
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // 握手任务以异常结束（TLS 握手失败）：记录后退出，由循环后校验统一抛「未能建立」。
                    // 不在此处直接抛出，保证失败信息统一、不掩盖握手失败的根本原因。
                    _handshakeFailure = ex;
                    break;
                }
                continue;
            }

            eapResponse = WrapPeapResponse(nextEapRequest[1], clientTlsData);
            nextEapRequest = await RoundTripAsync(eapResponse, cancellationToken);
            AssertPeapType(nextEapRequest);
            pendingServerData = ExtractPeapPayload(nextEapRequest);

            roundIndex++;
            if (onRoundCompleted != null)
                await onRoundCompleted(roundIndex);

            if (IsTlsEstablished)
                break;
        }

        if (!IsTlsEstablished)
        {
            if (_handshakeFailure != null)
                throw new InvalidOperationException($"TLS 握手失败：{_handshakeFailure.Message}", _handshakeFailure);

            throw new InvalidOperationException("TLS 隧道未能在 deadline 内建立。");
        }

        // 握手完成那轮，服务端仅下发服务器 Finished（收尾密文），尚未进入内层 Phase 2。
        // 按 PEAP 标准时序（draft-kamath-pppext-peapv0-00 附录 A），客户端须先回一条空
        // EAP-Response/PEAP（明文、无 TLS 负载）确认隧道建立，服务器才发内层 EAP-Identity 请求。
        // 握手完成后服务端可能还有收尾密文（如服务器 Finished 之后的空 record），
        // 已在循环中喂给客户端，这里不再重复喂入。

        // 发空确认：EAP-Response/PEAP，flags=0、无 TLS 负载。
        byte[] emptyAck = WrapPeapResponse(nextEapRequest[1], []);
        byte[] innerRequestEap = await RoundTripAsync(emptyAck, cancellationToken);
        AssertPeapType(innerRequestEap);

        // 服务器此时下发内层 EAP-Identity 请求密文，喂入客户端并读回内层明文。
        byte[] innerRequestTls = ExtractPeapPayload(innerRequestEap);
        PendingInnerRequest = innerRequestTls.Length > 0
            ? DecompressInnerRequest(_client.ReadInner(innerRequestTls), innerRequestEap[1])
            : [];
    }

    /// <summary>
    /// 握手完成后服务端下发、已解密的内层 EAP 请求明文（如内层 EAP-Identity / EAP-MSCHAPv2 挑战）。
    /// </summary>
    public byte[]? PendingInnerRequest { get; private set; }

    /// <summary>
    /// 提交一条内层 EAP 响应（明文），经隧道加密后回送服务端，并读回服务端下一条内层请求明文。
    /// </summary>
    /// <returns>服务端下一条内层请求明文；若服务端已结束（进入验证/最终阶段）返回 null，最终结果见 <see cref="LastFinalResult"/>。</returns>
    public async Task<byte[]?> SendInnerResponseAsync(byte[] innerResponsePlaintext, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_client == null || !_client.IsHandshakeComplete, this);

        // 客户端 → 服务器：把内层明文压缩为 MS-PEAP 格式后经 BouncyCastle 隧道加密写入发送队列。
        _client.WriteInner(CompressInnerResponse(innerResponsePlaintext));

        // 取出加密后的密文，封装为 EAP-Response/PEAP 提交服务端。
        byte[] ciphertext = _client.DrainClientSend();
        if (ciphertext.Length == 0)
            throw new InvalidOperationException("客户端未产出内层响应密文。");

        byte[] eapResponse = WrapPeapResponse(_lastEapRequestId, ciphertext);

        TransportResult result = await _transport.SendAsync(BuildAccessRequest(eapResponse), cancellationToken);
        _state = result.State;

        if (!result.IsChallenge)
        {
            // 服务端进入最终阶段（验证中 / Success / Failure）。
            LastFinalResult = result.Succeeded == true
                ? RadiusAuthenticationResult.Success()
                : RadiusAuthenticationResult.Fail("PEAP/MS-CHAPv2 认证失败");
            PendingInnerRequest = null;
            return null;
        }

        LastFinalResult = null;
        byte[] nextEapRequest = result.EapMessage!;
        // 记录服务端本轮外层 EAP-Request 标识符（内层交互同样遵循 RFC 3748 回显规则）。
        _lastEapRequestId = nextEapRequest[1];
        AssertPeapType(nextEapRequest);

        // 服务端下发的密文喂给客户端，读回内层明文。
        byte[] serverTlsData = ExtractPeapPayload(nextEapRequest);
        PendingInnerRequest = serverTlsData.Length > 0
            ? DecompressInnerRequest(_client.ReadInner(serverTlsData), nextEapRequest[1])
            : [];
        return PendingInnerRequest;
    }

    /// <summary>
    /// 提交内层 MS-CHAPv2 响应，并驱动完整的收尾流程直至服务端返回 Access-Accept / Reject。
    /// </summary>
    /// <remarks>
    /// wpa_supplicant 在提交内层 MS-CHAPv2 响应后，服务端并非立即 Accept，而是先发内层
    /// MS-CHAPv2 Success（OpCode=3，含 S= 认证器响应），客户端回 Success Response（OpCode=3，
    /// 无 S=），服务端再发 EAP-TLV Result-TLV，客户端回确认后服务端才发外层 EAP-Success
    /// （Access-Accept）。本方法封装这条收尾链，结束后结果见 <see cref="LastFinalResult"/>。
    /// </remarks>
    public async Task CompleteInnerMsChapV2Async(byte[] innerMsChapResponse, CancellationToken cancellationToken = default)
    {
        // 1. 提交 MS-CHAPv2 响应 → 服务端回内层 Success（OpCode=3，含 S=）。
        byte[]? innerSuccess = await SendInnerResponseAsync(innerMsChapResponse, cancellationToken);
        if (innerSuccess == null)
            return; // 服务端已直接结束（Accept / Reject）。

        if (innerSuccess.Length < 6 || innerSuccess[4] != EapMessage.TypeMsChapV2 || innerSuccess[5] != 0x03)
            throw new InvalidOperationException("期望内层 MS-CHAPv2 Success（OpCode=3），实际收到其他报文。");

        // 2. 回 Success Response（OpCode=3，回显 Success，无 S=）→ 服务端回 EAP-TLV Result-TLV。
        byte[] successResponse = EapMessage.Build(EapMessage.CodeResponse, innerSuccess[1], [EapMessage.TypeMsChapV2, 0x03]);
        byte[]? tlvResult = await SendInnerResponseAsync(successResponse, cancellationToken);
        if (tlvResult == null)
            return;

        // 3. 回 EAP-TLV 确认（Result-TLV Success）→ 服务端发外层 EAP-Success（Access-Accept）。
        byte[] tlvAck = EapMessage.Build(EapMessage.CodeResponse, tlvResult[1],
            [0x21, 0x80, 0x03, 0x00, 0x02, 0x00, 0x01]);
        await SendInnerResponseAsync(tlvAck, cancellationToken);
    }

    /// <summary>
    /// 最近一次内层交互后服务端的最终认证结果（Access-Accept / Access-Reject 对应）。
    /// 仅当内层认证进入最终阶段（服务端完成内层 MS-CHAPv2 校验）时非空。
    /// </summary>
    public RadiusAuthenticationResult? LastFinalResult { get; private set; }

    /// <summary>
    /// 构造隧道内 EAP-MSCHAPv2 响应报文（RFC 2759 附录 A）。
    /// </summary>
    /// <param name="innerChallenge">隧道内 EAP-MSCHAPv2 挑战报文（服务端 BuildInnerChallenge 生成）。</param>
    /// <returns>隧道内 EAP-MSCHAPv2 响应报文。</returns>
    /// <remarks>
    /// <para>挑战报文布局：</para>
    /// <code>
    ///   Code(1) + Identifier(1) + Length(2) + Type(26) + OpCode(1=Challenge) + MSCHAPv2-ID(1) + MS-Length(2) + Value-Size(16) + Challenge(16)
    /// </code>
    /// <para>响应报文布局（与服务端 MsChapV2Support.ExtractResponse 严格对齐）：</para>
    /// <code>
    ///   Code(2) + Identifier(1) + Length(2) + Type(26) + OpCode(2=Response) + MSCHAPv2-ID(1) + MS-Length(2) + Value-Size(49) + Value(49)
    ///   Value = Peer-Challenge(16) + Reserved(8) + NT-Response(24) + Flags(1)（Flags 在末尾）
    /// </code>
    /// </remarks>
    public byte[] BuildInnerMsChap2Response(byte[] innerChallenge)
    {
        if (NtHash == null)
            throw new InvalidOperationException("未设置 NtHash，无法构造内层 MS-CHAPv2 响应。");

        if (innerChallenge.Length < 26 || innerChallenge[4] != EapMessage.TypeMsChapV2 || innerChallenge[5] != 0x01)
            throw new InvalidOperationException("内层挑战报文不是合法的 EAP-MSCHAPv2 Challenge。");

        // 解析挑战：Identifier 回显、MSCHAPv2-ID 复用、16 字节 Challenge。
        byte identifier = innerChallenge[1];
        byte msChapId = innerChallenge[6];
        byte[] challenge = innerChallenge.AsSpan(10, 16).ToArray();

        // 生成 16 字节 Peer-Challenge。
        var peerChallenge = new byte[16];
        System.Security.Cryptography.RandomNumberGenerator.Fill(peerChallenge);

        // 计算 24 字节 NT-Response。
        string userName = UserName ?? "anonymous";
        byte[] ntResponse = MsChapV2.ChallengeResponse(challenge, peerChallenge, userName, NtHash);

        // 组装 Value(49) = PeerChallenge(16) + Reserved(8) + NTResponse(24) + Flags(1)。
        // 注意：RFC 2759 §4 的 Response Value 布局是 Flags 在末尾（与服务端 ExtractResponse 对齐）。
        var value = new byte[49];
        peerChallenge.CopyTo(value, 0);
        // Reserved[16..23] 保持 0。
        ntResponse.CopyTo(value, 24);
        value[48] = 0x00; // Flags（末尾，保留位，必须为 0）

        // 组装 MS-CHAPv2 负载：Type(26) + OpCode(2) + MSCHAPv2-ID + MS-Length(2) + Value-Size(49) + Value(49)。
        var payload = new byte[6 + 49];
        payload[0] = EapMessage.TypeMsChapV2;
        payload[1] = 0x02; // OpCode = Response
        payload[2] = msChapId;
        payload[3] = 0x00;          // MS-Length 高字节
        payload[4] = 0x36;          // MS-Length 低字节 = 54
        payload[5] = 49;            // Value-Size
        value.CopyTo(payload, 6);

        return EapMessage.Build(EapMessage.CodeResponse, identifier, payload);
    }

    /// <summary>
    /// 完成一轮 Access-Request / Access-Challenge 往返，返回服务端下发的 EAP-Request 报文（已重组分片）。
    /// </summary>
    private async Task<byte[]> RoundTripAsync(byte[] eapMessage, CancellationToken cancellationToken)
    {
        RadiusPacket request = BuildAccessRequest(eapMessage);
        _lastRequest = request;

        TransportResult result = await _transport.SendAsync(request, cancellationToken);
        _lastResult = result;

        if (!result.IsChallenge || result.EapMessage == null)
            throw new InvalidOperationException($"期望 Access-Challenge，实际 Code={result.Code}（Succeeded={result.Succeeded}）。");

        _state = result.State;
        // 记录服务端本轮外层 EAP-Request 的标识符，供下一轮响应回显（RFC 3748）。
        _lastEapRequestId = result.EapMessage[1];
        return result.EapMessage;
    }

    /// <summary>最近一次经 <see cref="RoundTripAsync"/> 发送的 Access-Request（用于重传去重测试）。</summary>
    private RadiusPacket? _lastRequest;

    /// <summary>最近一次 <see cref="RoundTripAsync"/> 收到的响应结果（用于与重传响应比对一致性）。</summary>
    private TransportResult? _lastResult;

    /// <summary>
    /// 重传最近一次发送的 Access-Request（相同 Identifier、Authenticator、源端口，不递增 Identifier），
    /// 返回服务端对重传请求的响应。用于验证服务端响应缓存对 TLS 握手轮次的重传去重。
    /// </summary>
    /// <remarks>
    /// 服务端命中响应缓存时应返回与首次完全一致的响应（<see cref="TransportResult.EapMessage"/> 与
    /// <see cref="TransportResult.State"/> 均相同），而非重新驱动 PEAP 状态机。
    /// </remarks>
    public async Task<TransportResult> RetransmitLastAsync(CancellationToken cancellationToken = default)
    {
        if (_lastRequest == null)
            throw new InvalidOperationException("尚无已发送的请求可重传。");

        return await _transport.SendAsync(_lastRequest, cancellationToken);
    }

    /// <summary>
    /// 获取最近一次 <see cref="RoundTripAsync"/> 的响应结果，用于与 <see cref="RetransmitLastAsync"/>
    /// 的重传响应比对一致性。
    /// </summary>
    public TransportResult? LastRoundResult => _lastResult;

    /// <summary>服务端最近一次外层 EAP-Request 的标识符（客户端响应必须回显）。</summary>
    private byte _lastEapRequestId;

    /// <summary>
    /// 构造携带 EAP-Message（含分片）与 Message-Authenticator 的 Access-Request。
    /// </summary>
    private RadiusPacket BuildAccessRequest(byte[] eapMessage)
    {
        var attributes = new List<RadiusAttribute>();
        byte identifier = NextIdentifier();

        // EAP-Message：按 253 字节分片（RFC 3579）。
        attributes.AddRange(EapMessage.SplitIntoAttributes(eapMessage));

        // State：回带服务端上一轮下发的令牌。
        if (_state != null)
            attributes.Add(new RadiusAttribute(RadiusAttributeType.State, _state));

        // 主叫站标识，供服务端会话记录。
        attributes.Add(new RadiusAttribute(RadiusAttributeType.CallingStationId, "00-11-22-33-44-55"));

        // Message-Authenticator：必须放在所有其他属性之后（RFC 3579），
        // 且计算时覆盖报文全部属性（含 State、CallingStationId），否则服务器校验失败。
        var messageAuth = new RadiusAttribute(RadiusAttributeType.MessageAuthenticator, new byte[RadiusAuthenticator.Length]);
        attributes.Add(messageAuth);
        byte[] messageAuthValue = RadiusAuthenticator.ComputeMessageAuthenticator(
            RadiusCode.AccessRequest, identifier, _requestAuthenticator, attributes, SharedSecret);
        int index = attributes.IndexOf(messageAuth);
        attributes[index] = new RadiusAttribute(RadiusAttributeType.MessageAuthenticator, messageAuthValue);

        return new RadiusPacket(RadiusCode.AccessRequest, identifier, _requestAuthenticator, attributes);
    }

    private byte _identifier;

    private byte NextIdentifier() => _identifier++;

    /// <summary>
    /// 封装 EAP-Response/PEAP（flags=0，无分片标志；服务端侧由 RADIUS 层做属性分片）。
    /// </summary>
    private static byte[] WrapPeapResponse(byte identifier, byte[] tlsData)
    {
        var result = new byte[6 + tlsData.Length];
        result[0] = EapMessage.CodeResponse;
        result[1] = identifier;
        int length = result.Length;
        result[2] = (byte)(length >> 8);
        result[3] = (byte)(length & 0xFF);
        result[4] = EapMessage.TypePeap;
        result[5] = 0x00; // flags
        tlsData.CopyTo(result, 6);
        return result;
    }

    /// <summary>
    /// 从 EAP-Request/PEAP 报文中提取 PEAP 负载（TLS 数据）。
    /// </summary>
    private static byte[] ExtractPeapPayload(byte[] eapRequest)
    {
        if (eapRequest.Length < 6 || eapRequest[4] != EapMessage.TypePeap)
            return [];

        return eapRequest.AsSpan(6).ToArray();
    }

    private static void AssertPeapType(byte[] eapRequest)
    {
        if (eapRequest.Length < 5 || eapRequest[0] != EapMessage.CodeRequest || eapRequest[4] != EapMessage.TypePeap)
            throw new InvalidOperationException("期望 EAP-Request/PEAP 报文。");
    }

    /// <summary>
    /// 把隧道内解密出的内层 EAP 请求明文（MS-PEAP 压缩格式，Type 开头）还原为完整 EAP 报文。
    /// 与服务端 PeapStateMachine.DecompressInnerEap 对称，但内层请求的 Code 恒为 Request。
    /// </summary>
    private static byte[] DecompressInnerRequest(byte[] innerPlaintext, byte outerIdentifier)
    {
        if (innerPlaintext.Length == 0)
            return [];

        int fullLength = innerPlaintext.Length + 4;
        var full = new byte[fullLength];
        full[0] = EapMessage.CodeRequest;
        full[1] = outerIdentifier;
        full[2] = (byte)(fullLength >> 8);
        full[3] = (byte)(fullLength & 0xFF);
        innerPlaintext.CopyTo(full, 4);
        return full;
    }

    /// <summary>
    /// 把完整格式的内层 EAP 响应压缩为 MS-PEAP 压缩格式（去掉 Code/Identifier/Length）。
    /// 与服务端 PeapStateMachine.CompressInnerEap 对称。
    /// </summary>
    private static byte[] CompressInnerResponse(byte[] fullEap)
        => fullEap.Length < 4 ? fullEap : fullEap[4..];

    public void Dispose()
    {
        _client?.Dispose();
    }
}
