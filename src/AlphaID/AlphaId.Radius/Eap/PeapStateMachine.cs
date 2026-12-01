namespace AlphaId.Radius.Eap;

/// <summary>
/// PEAP（Protected EAP）会话状态机。
/// </summary>
/// <remarks>
/// PEAP 建立一个 TLS 隧道，内层承载 MS-CHAPv2 认证。由于 RADIUS 是基于 UDP 的无连接协议，
/// PEAP 的 TLS 握手需要多轮交互，因此必须在服务器侧维护会话状态。
///
/// 状态机流转：
/// <code>
///   Start（发起 Identity 请求）
///     → TlsHandshake（TLS 握手，可能多轮）
///     → InnerMsChapV2（隧道内 MS-CHAPv2 认证）
///     → Success / Failure
/// </code>
///
/// 本类提供状态机的骨架与状态定义；TLS 握手的具体实现依赖 <see cref="IPeapTlsHandler"/>。
/// </remarks>
public sealed class PeapStateMachine
{
    private readonly IPeapTlsHandler _tlsHandler;

    public PeapStateMachine(IPeapTlsHandler tlsHandler)
    {
        _tlsHandler = tlsHandler;
    }

    /// <summary>
    /// PEAP 会话状态。
    /// </summary>
    public PeapState State { get; private set; } = PeapState.Start;

    /// <summary>
    /// 处理一个 EAP 响应，推进状态机，返回需要发送给客户端的 EAP 消息（可能为 null 表示无需回复）。
    /// </summary>
    public byte[]? ProcessResponse(ReadOnlySpan<byte> eapResponse)
    {
        var header = EapMessage.ParseHeader(eapResponse);

        switch (State)
        {
            case PeapState.Start:
            case PeapState.Identity:
                // 客户端返回 Identity，进入 TLS 握手阶段。
                State = PeapState.TlsHandshake;
                return _tlsHandler.StartHandshake();

            case PeapState.TlsHandshake:
                // 将握手数据交给 TLS 处理器。
                byte[]? next = _tlsHandler.ProcessHandshake(eapResponse);
                if (_tlsHandler.IsHandshakeComplete)
                {
                    State = PeapState.InnerMsChapV2;
                    // 握手完成后，发起内层 MS-CHAPv2 挑战。
                    return _tlsHandler.StartInnerAuthentication();
                }
                return next;

            case PeapState.InnerMsChapV2:
                // 内层认证完成。
                State = _tlsHandler.IsInnerAuthenticationSuccessful ? PeapState.Success : PeapState.Failure;
                return _tlsHandler.FinishInnerAuthentication();

            default:
                return null;
        }
    }

    /// <summary>
    /// 发起 PEAP 会话，返回首个需要发送给客户端的 EAP 消息（Identity 请求）。
    /// </summary>
    public byte[] Start()
    {
        State = PeapState.Start;
        return EapMessage.Build(EapMessage.CodeRequest, 1, [EapMessage.TypeIdentity]);
    }
}

/// <summary>
/// PEAP 会话状态。
/// </summary>
public enum PeapState
{
    /// <summary>初始状态。</summary>
    Start,

    /// <summary>等待客户端返回身份。</summary>
    Identity,

    /// <summary>TLS 握手阶段。</summary>
    TlsHandshake,

    /// <summary>隧道内 MS-CHAPv2 认证阶段。</summary>
    InnerMsChapV2,

    /// <summary>认证成功。</summary>
    Success,

    /// <summary>认证失败。</summary>
    Failure,
}

/// <summary>
/// PEAP TLS 握手处理器抽象。隔离 TLS 实现的复杂性，便于替换（自实现 / 委托系统 SslStream / 第三方库）。
/// </summary>
public interface IPeapTlsHandler
{
    /// <summary>启动 TLS 握手，返回首个握手消息。</summary>
    byte[] StartHandshake();

    /// <summary>处理客户端握手消息，返回下一个握手消息（若完成则可能为 null）。</summary>
    byte[] ProcessHandshake(ReadOnlySpan<byte> data);

    /// <summary>TLS 握手是否已完成。</summary>
    bool IsHandshakeComplete { get; }

    /// <summary>握手完成后发起内层认证（MS-CHAPv2 挑战）。</summary>
    byte[] StartInnerAuthentication();

    /// <summary>内层认证是否成功。</summary>
    bool IsInnerAuthenticationSuccessful { get; }

    /// <summary>完成内层认证，返回最终的 EAP 成功/失败消息。</summary>
    byte[] FinishInnerAuthentication();
}
