using AlphaId.Radius;

namespace AlphaId.RadiusService.Tests;

/// <summary>
/// 模拟 NAS 与 RADIUS 服务端之间的一轮「Access-Request → 响应」传输抽象。
/// </summary>
/// <remarks>
/// 抽象传输层，使模拟 NAS 驱动既能在进程内直调 <see cref="EapSessionManager"/> 快速验证协议逻辑，
/// 也能经真实 UDP 回环连接 <see cref="RadiusUdpServer"/> 验证传输层（分片、认证器、状态令牌）行为。
/// </remarks>
public interface IRadiusTransport
{
    /// <summary>
    /// 发送一个 Access-Request，返回服务端的响应。
    /// </summary>
    /// <param name="request">Access-Request 报文。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>服务端响应（Access-Challenge 或 Access-Accept / Access-Reject）。</returns>
    Task<TransportResult> SendAsync(RadiusPacket request, CancellationToken cancellationToken);
}

/// <summary>
/// 一轮传输的结果：可能是「继续挑战」（含 EAP 消息与 State 令牌），也可能是「最终结果」（Accept / Reject）。
/// </summary>
public readonly struct TransportResult
{
    private TransportResult(RadiusCode code, byte[]? eapMessage, byte[]? state, bool? succeeded)
    {
        Code = code;
        EapMessage = eapMessage;
        State = state;
        Succeeded = succeeded;
    }

    /// <summary>响应报文类型（Access-Challenge / Access-Accept / Access-Reject）。</summary>
    public RadiusCode Code { get; }

    /// <summary>EAP 消息（挑战轮，已重组分片）；最终轮为空。</summary>
    public byte[]? EapMessage { get; }

    /// <summary>State 令牌（挑战轮）；最终轮为空。</summary>
    public byte[]? State { get; }

    /// <summary>最终认证是否成功（仅最终轮有效，挑战轮为 null）。</summary>
    public bool? Succeeded { get; }

    /// <summary>是否为「继续挑战」响应（Access-Challenge）。</summary>
    public bool IsChallenge => Code == RadiusCode.AccessChallenge;

    /// <summary>创建「继续挑战」结果。</summary>
    public static TransportResult Challenge(byte[] eapMessage, byte[]? state) => new(RadiusCode.AccessChallenge, eapMessage, state, null);

    /// <summary>创建「最终」结果。</summary>
    public static TransportResult Final(RadiusCode code, bool succeeded) => new(code, null, null, succeeded);
}
