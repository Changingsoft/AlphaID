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
    private readonly TimeSpan _receiveTimeout;

    /// <summary>
    /// 创建一个连接指定服务器端点的 UDP 传输。
    /// </summary>
    /// <param name="serverEndPoint">RADIUS 服务器监听端点。</param>
    /// <param name="sharedSecret">NAS 客户端共享密钥。</param>
    /// <param name="receiveTimeout">
    /// 单次响应接收超时（默认 5 秒）。超大证书触发 PEAP 协议层分片等重场景下，
    /// 服务端 TLS 握手（多分片重组 + RSA 签名）耗时可能超过默认值，此时应显式调大，
    /// 避免真实 UDP 联调在机器负载较高时误报超时。
    /// </param>
    public UdpRadiusTransport(IPEndPoint serverEndPoint, string sharedSecret, TimeSpan? receiveTimeout = null)
    {
        _serverEndPoint = serverEndPoint;
        _sharedSecret = sharedSecret;
        _receiveTimeout = receiveTimeout ?? TimeSpan.FromSeconds(5);
        _udp = new UdpClient(AddressFamily.InterNetwork);
    }

    public async Task<TransportResult> SendAsync(RadiusPacket request, CancellationToken cancellationToken)
    {
        byte[] requestBytes = request.Encode();
        await _udp.SendAsync(requestBytes, _serverEndPoint, cancellationToken).ConfigureAwait(false);

        // 等待响应。Access-Challenge / Accept / Reject 均为单播回发。
        RadiusPacket response = await ReceiveResponseAsync(request, cancellationToken).ConfigureAwait(false);

        if (response.Code == RadiusCode.AccessChallenge)
        {
            // 重组 RADIUS 属性层分片（253 字节 EAP-Message 属性拼接）。
            byte[] eapMessage = ReassembleEapMessage(response);

            // 若为 PEAP 协议层分片（RFC 2716 flags 的 M 位），继续接收后续 Access-Challenge 分片，
            // 直到收齐完整 TLS 数据。
            if (AlphaId.Radius.Eap.PeapFragmentation.NeedsFragmentation(eapMessage)
                || IsPeapFragment(eapMessage))
            {
                eapMessage = await ReassemblePeapFragmentsAsync(request, response, eapMessage, cancellationToken)
                    .ConfigureAwait(false);
            }

            byte[]? state = response.GetAttribute(RadiusAttributeType.State)?.Value;
            return TransportResult.Challenge(eapMessage, state);
        }

        bool succeeded = response.Code == RadiusCode.AccessAccept;
        return TransportResult.Final(response.Code, succeeded);
    }

    /// <summary>
    /// 接收并校验一个响应报文（Response Authenticator）。
    /// </summary>
    private async Task<RadiusPacket> ReceiveResponseAsync(RadiusPacket request, CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_receiveTimeout);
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
        VerifyResponseAuthenticator(response, request);
        return response;
    }

    /// <summary>
    /// 判断一个 EAP 报文是否为 PEAP 分片（含 L 或 M 标志位）。
    /// </summary>
    private static bool IsPeapFragment(byte[] eapMessage)
    {
        if (eapMessage.Length < 6 || eapMessage[4] != AlphaId.Radius.Eap.EapMessage.TypePeap)
            return false;

        byte flags = eapMessage[5];
        const byte lengthIncluded = 0x80;
        const byte moreFragments = 0x40;
        return (flags & (lengthIncluded | moreFragments)) != 0;
    }

    /// <summary>
    /// 重组 PEAP 协议层分片：持续接收 Access-Challenge 分片，直到收齐完整 TLS 数据。
    /// </summary>
    private async Task<byte[]> ReassemblePeapFragmentsAsync(
        RadiusPacket request, RadiusPacket firstResponse, byte[] firstEapMessage, CancellationToken cancellationToken)
    {
        var reassembler = new AlphaId.Radius.Eap.PeapFragmentation.Reassembler();

        // 喂入首片。
        RadiusPacket current = firstResponse;
        byte[] currentEap = firstEapMessage;

        while (true)
        {
            if (reassembler.TryAppend(currentEap, out byte[] assembled))
                return assembled;

            // 继续接收下一个分片。
            current = await ReceiveResponseAsync(request, cancellationToken).ConfigureAwait(false);
            currentEap = ReassembleEapMessage(current);
        }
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
        => AlphaId.Radius.Eap.EapMessage.JoinFromAttributes(packet);

    public void Dispose() => _udp.Dispose();
}
