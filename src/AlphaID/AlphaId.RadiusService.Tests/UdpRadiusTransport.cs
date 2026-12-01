using AlphaId.Radius;
using System.Net;
using System.Net.Sockets;

namespace AlphaId.RadiusService.Tests;

/// <summary>
/// 真实 UDP 传输实现：经 UDP 回环连接 <see cref="RadiusUdpServer"/>，完整走 RADIUS 报文编解码、
/// EAP-Message 分片重组、State 令牌提取与 Response Authenticator 校验。
/// </summary>
/// <remarks>
/// 这是「真实 UDP 传输层联调」的关键组件。它验证 <see cref="RadiusUdpServer"/> 的
/// 报文收发、253 字节 EAP 分片、Message-Authenticator 计算与响应认证器校验是否正确。
/// </remarks>
public sealed class UdpRadiusTransport : IRadiusTransport, IDisposable
{
    private readonly UdpClient _udp;
    private readonly IPEndPoint _serverEndPoint;
    private readonly string _sharedSecret;

    /// <summary>
    /// 创建一个连接指定服务器端点的 UDP 传输。
    /// </summary>
    /// <param name="serverEndPoint">RADIUS 服务器监听端点。</param>
    /// <param name="sharedSecret">NAS 客户端共享密钥。</param>
    public UdpRadiusTransport(IPEndPoint serverEndPoint, string sharedSecret)
    {
        _serverEndPoint = serverEndPoint;
        _sharedSecret = sharedSecret;
        _udp = new UdpClient(AddressFamily.InterNetwork);
    }

    public async Task<TransportResult> SendAsync(RadiusPacket request, CancellationToken cancellationToken)
    {
        byte[] requestBytes = request.Encode();
        await _udp.SendAsync(requestBytes, _serverEndPoint, cancellationToken).ConfigureAwait(false);

        // 等待响应。Access-Challenge / Accept / Reject 均为单播回发。
        // 加超时保护，避免服务器静默丢弃报文时客户端永久阻塞。
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));
        UdpReceiveResult receive;
        try
        {
            receive = await _udp.ReceiveAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"等待 RADIUS 服务器响应超时（请求 Identifier={request.Identifier}）。");
        }

        RadiusPacket response = RadiusPacketParser.Parse(receive.Buffer);

        // 校验响应认证器（Response Authenticator），确保报文来自持有共享密钥的服务器。
        VerifyResponseAuthenticator(response, request);

        if (response.Code == RadiusCode.AccessChallenge)
        {
            byte[] eapMessage = ReassembleEapMessage(response);
            byte[]? state = response.GetAttribute(RadiusAttributeType.State)?.Value;
            return TransportResult.Challenge(eapMessage, state);
        }

        bool succeeded = response.Code == RadiusCode.AccessAccept;
        return TransportResult.Final(response.Code, succeeded);
    }

    /// <summary>
    /// 校验响应报文的 Response Authenticator（RFC 2865 §3）。
    /// </summary>
    private void VerifyResponseAuthenticator(RadiusPacket response, RadiusPacket request)
    {
        byte[] computed = RadiusAuthenticator.ComputeResponse(
            response.Code, response.Identifier, request.Authenticator, response.Attributes, _sharedSecret);

        if (!System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(computed, response.Authenticator))
            throw new InvalidOperationException("响应报文的 Response Authenticator 校验失败。");
    }

    /// <summary>
    /// 重组 EAP-Message 属性（RFC 3579：EAP-Message 可能按 253 字节拆分为多个属性，按顺序拼接）。
    /// </summary>
    private static byte[] ReassembleEapMessage(RadiusPacket packet)
    {
        var parts = packet.GetAttributes(RadiusAttributeType.EapMessage).ToList();
        int total = parts.Sum(a => a.Value.Length);
        var buffer = new byte[total];
        int offset = 0;
        foreach (var part in parts)
        {
            part.Value.CopyTo(buffer, offset);
            offset += part.Value.Length;
        }
        return buffer;
    }

    public void Dispose() => _udp.Dispose();
}
