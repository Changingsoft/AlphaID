using AlphaId.Radius;
using AlphaId.Radius.Authentication;
using AlphaId.RadiusService.Eap;
using System.Net;

namespace AlphaId.RadiusService.Tests;

/// <summary>
/// 进程内传输实现：直接调用 <see cref="EapSessionManager"/>，绕过 UDP，聚焦 PEAP/TLS 协议逻辑。
/// </summary>
/// <remarks>
/// 这是模拟 NAS 驱动的默认传输。它复用了服务端 EAP 会话管理器的完整状态机，
/// 仅跳过 RADIUS UDP 报文编解码与认证器校验，适合快速、稳定地验证协议行为。
/// 真实 UDP 传输见 <see cref="UdpRadiusTransport"/>。
/// 进程内无真实来源 IP，统一以回环地址作为会话绑定来源。
/// </remarks>
public sealed class InProcessRadiusTransport(EapSessionManager sessionManager, RadiusClient client) : IRadiusTransport
{
    public async Task<TransportResult> SendAsync(RadiusPacket request, CancellationToken cancellationToken)
    {
        EapRoundResult result = await sessionManager.ProcessAsync(request, client, IPAddress.Loopback, cancellationToken);

        if (result.Kind == EapRoundKind.Challenge)
        {
            byte[]? state = result.State == null ? null : System.Text.Encoding.UTF8.GetBytes(result.State);
            return TransportResult.Challenge(result.EapMessage!, state);
        }

        var final = result.FinalResult!;
        return TransportResult.Final(final.Succeeded ? RadiusCode.AccessAccept : RadiusCode.AccessReject, final.Succeeded);
    }
}
