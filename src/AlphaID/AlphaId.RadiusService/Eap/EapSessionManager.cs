using AlphaId.Radius;
using AlphaId.Radius.Authentication;
using AlphaId.Radius.Eap;
using AlphaId.RadiusService.Security;
using Microsoft.Extensions.Logging;
using System.Threading;

namespace AlphaId.RadiusService.Eap;

/// <summary>
/// 表示 EAP 认证的一轮处理结果。
/// </summary>
public sealed class EapRoundResult
{
    private EapRoundResult(EapRoundKind kind, byte[]? eapMessage, string? state, RadiusAuthenticationResult? finalResult)
    {
        Kind = kind;
        EapMessage = eapMessage;
        State = state;
        FinalResult = finalResult;
    }

    /// <summary>本轮结果类型。</summary>
    public EapRoundKind Kind { get; }

    /// <summary>需要发回的 EAP 消息（挑战轮或最终成功/失败）。</summary>
    public byte[]? EapMessage { get; }

    /// <summary>会话 State 令牌（挑战轮返回，需随 Access-Challenge 下发，供客户端下一轮带回）。</summary>
    public string? State { get; }

    /// <summary>最终认证结果（仅 Kind 为 Final 时非空）。</summary>
    public RadiusAuthenticationResult? FinalResult { get; }

    /// <summary>创建"继续挑战"结果（返回 Access-Challenge）。</summary>
    public static EapRoundResult Challenge(byte[] eapMessage, string state) => new(EapRoundKind.Challenge, eapMessage, state, null);

    /// <summary>创建"最终"结果（返回 Access-Accept 或 Access-Reject）。</summary>
    public static EapRoundResult Final(RadiusAuthenticationResult result) => new(EapRoundKind.Final, null, null, result);
}

/// <summary>
/// EAP 轮次结果类型。
/// </summary>
public enum EapRoundKind
{
    /// <summary>需要继续挑战（返回 Access-Challenge）。</summary>
    Challenge,

    /// <summary>认证结束（返回 Access-Accept 或 Access-Reject）。</summary>
    Final,
}

/// <summary>
/// EAP 认证会话管理器：识别 EAP 请求、驱动 PEAP 状态机、维护跨轮会话。
/// </summary>
public sealed class EapSessionManager(
    EapSessionStore sessionStore,
    IPasswordAuthenticator passwordAuthenticator,
    ICertificateProvider certificateProvider,
    ILogger<EapSessionManager> logger)
{
    private readonly EapSessionStore _sessionStore = sessionStore;
    private readonly IPasswordAuthenticator _passwordAuthenticator = passwordAuthenticator;
    private readonly ICertificateProvider _certificateProvider = certificateProvider;
    private readonly ILogger<EapSessionManager> _logger = logger;

    /// <summary>
    /// 判断一个 Access-Request 是否为 EAP 认证请求（含 EAP-Message 属性且无 PAP/MS-CHAPv2 属性）。
    /// </summary>
    public static bool IsEapRequest(RadiusPacket request)
        => request.GetAttribute(RadiusAttributeType.EapMessage) != null;

    /// <summary>
    /// 处理一个 EAP 认证轮次。
    /// </summary>
    /// <param name="request">Access-Request。</param>
    /// <param name="client">NAS 客户端。</param>
    /// <param name="remoteIp">请求来源 IP（用于会话绑定，防止 State 令牌泄露后被跨 IP 续接）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>本轮结果。</returns>
    public async Task<EapRoundResult> ProcessAsync(RadiusPacket request, RadiusClient client, System.Net.IPAddress remoteIp, CancellationToken cancellationToken)
    {
        // 提取 State 属性（若有，说明是会话的后续轮次）。
        string? state = request.GetString(RadiusAttributeType.State);
        EapSession? session = _sessionStore.Get(state, remoteIp);

        // 提取 EAP 消息（RFC 3579：EAP-Message 属性可多次出现，需拼接）。
        byte[] eapMessage = EapMessage.JoinFromAttributes(request);

        if (session == null)
        {
            // 新会话：创建 PEAP 状态机并启动。
            // 用 BouncyCastle 实现 TLS 隧道，以便导出 RFC 5216 MSK（SslStream 无法导出 master secret）。
            var tlsHandler = new BouncyCastlePeapTlsHandler(_certificateProvider, _logger);
            var stateMachine = new PeapStateMachine(tlsHandler, _logger);
            session = new EapSession
            {
                CallingStationId = request.GetString(RadiusAttributeType.CallingStationId),
                SharedSecret = client.SharedSecret,
                SourceIpAddress = remoteIp,
                StateMachine = stateMachine,
            };
            string newState = _sessionStore.Create(session);

            // 首个 EAP 消息：若客户端未带 EAP-Identity，发起 Identity 请求。
            byte[]? firstRequest;
            if (eapMessage.Length == 0)
            {
                firstRequest = stateMachine.Start();
            }
            else
            {
                firstRequest = await stateMachine.ProcessResponseAsync(eapMessage);
            }

            return firstRequest == null
                ? EapRoundResult.Final(RadiusAuthenticationResult.Fail("EAP 会话启动失败"))
                : EapRoundResult.Challenge(firstRequest, newState);
        }

        // 已有会话：推进状态机。先做客户端 PEAP 协议层分片重组（RFC 2716）。
        // 客户端在 TLS 握手阶段回传的大块数据（ClientKeyExchange + ChangeCipherSpec + Finished
        // 等）会超过单 RADIUS 报文承载，被按 L/M 标志拆成多个 PEAP 分片。这里用会话内的
        // Reassembler 跨多轮累积，收齐前不推进状态机，仅回空 ACK 催收下一片。
        //
        // 串行化：RADIUS 客户端超时重传的同一报文会以多个并发 Task 进入本方法，若不加锁，
        // 两个并发请求会同时驱动同一个有状态的 PeapStateMachine（及其内部 SslStream），
        // 触发 Schannel「another read operation is pending」并破坏 TLS 解密状态（0x80090330）。
        // 因此对已有会话的整段处理用会话级 SemaphoreSlim 串行化。
        await session.ProcessingLock.WaitAsync(cancellationToken);
        try
        {
            return await ProcessExistingSessionAsync(session, eapMessage, remoteIp, cancellationToken);
        }
        finally
        {
            session.ProcessingLock.Release();
        }
    }

    /// <summary>
    /// 处理已有会话的后续轮次（在持有会话级串行化锁的前提下）。
    /// </summary>
    private async Task<EapRoundResult> ProcessExistingSessionAsync(EapSession session, byte[] eapMessage, System.Net.IPAddress remoteIp, CancellationToken cancellationToken)
    {
        byte[]? clientEap = TryReassembleClientFragment(session, eapMessage);
        if (clientEap == null)
        {
            // 分片未收齐：回一个空的 EAP-Request/PEAP（flags=0，无 TLS 数据）作为 ACK，
            // 提示客户端继续发送下一片（RFC 2716 §3.2）。CreateFragmentAck 会正确推进标识符。
            byte[] ack = session.StateMachine.CreateFragmentAck();
            return EapRoundResult.Challenge(ack, session.State);
        }

        byte[]? next = await session.StateMachine.ProcessResponseAsync(clientEap);
        if (next != null)
        {
            return EapRoundResult.Challenge(next, session.State);
        }

        // 状态机返回 null 有两种情况：
        // 1. 进入 AwaitingInnerVerification：内层 MS-CHAPv2 响应已收齐，需完成密码校验。
        // 2. 进入 Success：内层认证（含 MS-CHAPv2 Success/Ack 与 EAP-TLV 收尾）已全部完成，
        //    直接结束会话、发外层 EAP-Success。
        if (session.StateMachine.State == PeapState.AwaitingInnerVerification)
        {
            return await VerifyInnerMsChapV2AndBeginSuccessAsync(session, remoteIp, cancellationToken);
        }

        if (session.StateMachine.State == PeapState.Success)
        {
            // 内层认证成功，发外层 EAP-Success（Access-Accept），并携带 MS-MPPE 会话密钥。
            _sessionStore.Remove(session.State, remoteIp);
            return EapRoundResult.Final(RadiusAuthenticationResult.Success(
                mppeSendKey: session.MppeSendKey, mppeRecvKey: session.MppeRecvKey));
        }

        // 其余情况（如 Failure）视为失败。
        _sessionStore.Remove(session.State, remoteIp);
        return EapRoundResult.Final(RadiusAuthenticationResult.Fail("PEAP 认证失败"));
    }

    /// <summary>
    /// 尝试用会话内的 Reassembler 重组客户端发来的 PEAP 协议层分片（RFC 2716）。
    /// </summary>
    /// <param name="session">当前会话。</param>
    /// <param name="eapMessage">本轮收到的完整 EAP 报文（已做 RADIUS 属性层拼接）。</param>
    /// <returns>重组完成的完整 EAP 报文；若分片尚未收齐（还需等待下一片）则返回 null。</returns>
    private byte[]? TryReassembleClientFragment(EapSession session, byte[] eapMessage)
    {
        // 仅当报文是 PEAP 类型时才需要协议层重组；Identity / MS-CHAPv2 等短报文直接返回。
        if (eapMessage.Length < 5 || eapMessage[4] != EapMessage.TypePeap)
        {
            _logger.LogDebug("客户端 EAP 报文非 PEAP 类型（长度={Length}），不做协议层重组", eapMessage.Length);
            return eapMessage;
        }

        try
        {
            byte flags = eapMessage.Length >= 6 ? eapMessage[5] : (byte)0;
            _logger.LogDebug("客户端 PEAP 报文进入分片重组（flags=0x{Flags:X2}，长度={Length}）", flags, eapMessage.Length);
            _logger.LogDebug("客户端 PEAP 原始报文 HEX：{Hex}", Convert.ToHexString(eapMessage));
            // 分片可能跨多轮 Access-Request 到达：先喂入本轮数据，收齐则返回完整报文。
            bool complete = session.ClientReassembler.TryAppend(eapMessage, out byte[] assembled);
            _logger.LogDebug("客户端 PEAP 分片重组结果：Complete={Complete}", complete);
            return complete ? assembled : null;
        }
        catch (EapFormatException ex)
        {
            _logger.LogWarning("客户端 PEAP 分片重组失败：{Message}", ex.Message);
            // 分片序列非法：重置累积状态，把本轮报文原样交还状态机，由其按协议规范回 EAP-Failure。
            session.ClientReassembler.Reset();
            return eapMessage;
        }
    }

    /// <summary>
    /// 完成内层 MS-CHAPv2 密码校验，并在校验通过时驱动状态机发出内层 MS-CHAPv2 Success
    /// （含认证器响应）进入收尾序列，而非直接结束会话。
    /// </summary>
    /// <remarks>
    /// wpa_supplicant 要求内层 MS-CHAPv2 校验通过后，服务器继续发内层 Success（OpCode=3，
    /// 携带 <c>S=</c>）、收到客户端 Ack 后发 EAP-TLV Result-TLV，最后才发外层 EAP-Success。
    /// 直接发外层 EAP-Success 会被客户端判为认证失败。因此这里校验通过后返回 Challenge
    /// （内层 Success），保留会话等待后续轮次，而非返回 Final。
    /// </remarks>
    private async Task<EapRoundResult> VerifyInnerMsChapV2AndBeginSuccessAsync(EapSession session, System.Net.IPAddress remoteIp, CancellationToken cancellationToken)
    {
        var stateMachine = session.StateMachine;
        byte[]? challenge = stateMachine.InnerMsChapChallenge;
        byte[]? response = stateMachine.InnerMsChap2Response;
        string? userName = stateMachine.UserName;

        if (challenge == null || response == null || userName == null)
        {
            return EapRoundResult.Final(RadiusAuthenticationResult.Fail("PEAP 内层认证数据不完整"));
        }

        // 获取用户 NT 哈希并校验。
        string? ntHashHex = await _passwordAuthenticator.GetNtHashAsync(userName, cancellationToken);
        if (ntHashHex == null)
        {
            return EapRoundResult.Final(RadiusAuthenticationResult.Fail("该账户未同步无线认证凭据，请重置密码后再试"));
        }

        byte[] ntPasswordHash = IdSubjects.NtHash.Parse(ntHashHex);
        // 复用公共解析，保证与单轮 MS-CHAPv2 及内层提取的偏移一致。
        (byte[] peerChallenge, byte[] ntResponse) = MsChapV2.ParseResponse(response);

        _logger.LogDebug(
            "[诊断] MS-CHAPv2 校验参数：UserName={UserName}，challenge={Challenge}，peerChallenge={Peer}，ntResponse={NtResp}，ntHash={NtHash}",
            userName, Convert.ToHexString(challenge), Convert.ToHexString(peerChallenge),
            Convert.ToHexString(ntResponse), ntHashHex);

        bool success = MsChapV2.VerifyResponse(ntResponse, challenge, peerChallenge, userName, ntPasswordHash);
        if (!success)
        {
            _sessionStore.Remove(session.State, remoteIp);
            return EapRoundResult.Final(RadiusAuthenticationResult.Fail("PEAP/MS-CHAPv2 认证失败"));
        }

        // 校验通过：从 TLS 会话导出 MSK（RFC 5216）派生 MS-MPPE 会话密钥。
        // WPA/WPA2-Enterprise 依赖这两个密钥生成 PMK，缺失会导致客户端最终「连接失败」。
        // 注意：PEAP 的 PMK 来自外层 TLS 的 MSK，而非内层 MS-CHAPv2 的 RFC 3079 密钥。
        byte[]? msk = stateMachine.GetMsk();
        if (msk == null || msk.Length < 64)
        {
            _sessionStore.Remove(session.State, remoteIp);
            return EapRoundResult.Final(RadiusAuthenticationResult.Fail("PEAP TLS 会话未导出主会话密钥"));
        }

        (byte[] sendKey, byte[] recvKey) = MskDerivation.SplitServerMppeKeys(msk);
        session.MppeSendKey = sendKey;
        session.MppeRecvKey = recvKey;

        // 校验通过：发内层 MS-CHAPv2 Success，进入 AwaitingMsChapAck，继续会话。
        byte[] innerSuccess = stateMachine.BeginInnerSuccess(ntPasswordHash);
        return EapRoundResult.Challenge(innerSuccess, session.State);
    }
}
