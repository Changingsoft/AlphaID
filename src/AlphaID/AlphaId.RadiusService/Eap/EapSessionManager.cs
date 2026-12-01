using AlphaId.Radius;
using AlphaId.Radius.Authentication;
using AlphaId.Radius.Eap;
using AlphaId.RadiusService.Security;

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
    ICertificateProvider certificateProvider)
{
    private readonly EapSessionStore _sessionStore = sessionStore;
    private readonly IPasswordAuthenticator _passwordAuthenticator = passwordAuthenticator;
    private readonly ICertificateProvider _certificateProvider = certificateProvider;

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
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>本轮结果。</returns>
    public async Task<EapRoundResult> ProcessAsync(RadiusPacket request, RadiusClient client, CancellationToken cancellationToken)
    {
        // 提取 State 属性（若有，说明是会话的后续轮次）。
        string? state = request.GetString(RadiusAttributeType.State);
        EapSession? session = _sessionStore.Get(state);

        // 提取 EAP 消息（RFC 3579：EAP-Message 属性可多次出现，需拼接）。
        byte[] eapMessage = GetEapMessage(request);

        if (session == null)
        {
            // 新会话：创建 PEAP 状态机并启动。
            var tlsHandler = new SslStreamPeapTlsHandler(_certificateProvider);
            var stateMachine = new PeapStateMachine(tlsHandler);
            session = new EapSession
            {
                CallingStationId = request.GetString(RadiusAttributeType.CallingStationId),
                SharedSecret = client.SharedSecret,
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
                firstRequest = stateMachine.ProcessResponse(eapMessage);
            }

            return firstRequest == null
                ? EapRoundResult.Final(RadiusAuthenticationResult.Fail("EAP 会话启动失败"))
                : EapRoundResult.Challenge(firstRequest, newState);
        }

        // 已有会话：推进状态机。
        byte[]? next = session.StateMachine.ProcessResponse(eapMessage);

        if (next != null)
        {
            return EapRoundResult.Challenge(next, session.State);
        }

        // 状态机返回 null，说明已进入待验证状态，需完成内层 MS-CHAPv2 校验。
        RadiusAuthenticationResult result = await VerifyInnerMsChapV2Async(session, cancellationToken);
        _sessionStore.Remove(session.State);
        return EapRoundResult.Final(result);
    }

    private async Task<RadiusAuthenticationResult> VerifyInnerMsChapV2Async(EapSession session, CancellationToken cancellationToken)
    {
        var stateMachine = session.StateMachine;
        byte[]? challenge = stateMachine.InnerMsChapChallenge;
        byte[]? response = stateMachine.InnerMsChap2Response;
        string? userName = stateMachine.UserName;

        if (challenge == null || response == null || userName == null)
        {
            return RadiusAuthenticationResult.Fail("PEAP 内层认证数据不完整");
        }

        // 获取用户 NT 哈希并校验。
        string? ntHashHex = await _passwordAuthenticator.GetNtHashAsync(userName, cancellationToken);
        if (ntHashHex == null)
        {
            return RadiusAuthenticationResult.Fail("该账户未同步无线认证凭据，请重置密码后再试");
        }

        byte[] ntPasswordHash = IdSubjects.NtHash.Parse(ntHashHex);
        byte[] peerChallenge = response.AsSpan(2, MsChapV2.PeerChallengeLength).ToArray();
        byte[] ntResponse = response.AsSpan(26, 24).ToArray();

        bool success = MsChapV2.VerifyResponse(ntResponse, challenge, peerChallenge, userName, ntPasswordHash);
        return success
            ? RadiusAuthenticationResult.Success()
            : RadiusAuthenticationResult.Fail("PEAP/MS-CHAPv2 认证失败");
    }

    private static byte[] GetEapMessage(RadiusPacket request)
    {
        // RFC 3579：EAP-Message 属性可能分段，需按出现顺序拼接。
        var eapAttributes = request.GetAttributes(RadiusAttributeType.EapMessage).ToList();
        if (eapAttributes.Count == 0)
            return [];

        int totalLength = eapAttributes.Sum(a => a.Value.Length);
        var result = new byte[totalLength];
        int offset = 0;
        foreach (var attr in eapAttributes)
        {
            attr.Value.CopyTo(result, offset);
            offset += attr.Value.Length;
        }
        return result;
    }
}
