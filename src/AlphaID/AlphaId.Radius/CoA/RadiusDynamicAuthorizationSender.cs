using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace AlphaId.Radius.CoA;

/// <summary>
/// 基于 UDP 的 RFC 5176 动态授权客户端（DAC）：发送 Disconnect-Request / CoA-Request，
/// 等待并校验 Disconnect-ACK/NAK、CoA-ACK/NAK；超时按配置次数重试。
/// </summary>
/// <remarks>
/// 无状态、可复用（线程安全）：每次发送创建独立 UDP 套接字与随机 Identifier。
/// 响应必须同时满足「Identifier 与请求一致」「响应码为 ACK/NAK」「响应认证器校验通过」才被接受；
/// 不匹配的报文被忽略，直到超时。
/// </remarks>
public sealed class RadiusDynamicAuthorizationSender : IRadiusDynamicAuthorizationSender
{
    private readonly int _timeoutMilliseconds;
    private readonly int _attempts;

    /// <summary>使用默认参数（单次等待 3000 毫秒、重试 2 次）创建发送器。</summary>
    public RadiusDynamicAuthorizationSender() : this(3000, 2)
    {
    }

    /// <summary>
    /// 创建发送器。
    /// </summary>
    /// <param name="timeoutMilliseconds">单次等待响应超时（毫秒）。</param>
    /// <param name="attempts">最大发送次数（含首次）。</param>
    public RadiusDynamicAuthorizationSender(int timeoutMilliseconds, int attempts = 2)
    {
        _timeoutMilliseconds = Math.Max(1, timeoutMilliseconds);
        _attempts = Math.Max(1, attempts);
    }

    /// <inheritdoc />
    public Task<RadiusCoAResult> SendDisconnectAsync(
        RadiusClient client,
        IPAddress nasAddress,
        string? userName,
        string? acctSessionId,
        IPAddress? framedIpAddress,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(nasAddress);

        if (!client.SupportsCoA)
            return Task.FromResult(RadiusCoAResult.Failure("该 NAS 客户端未启用 CoA 支持。"));

        string secret = ResolveSecret(client);
        byte identifier = (byte)RandomNumberGenerator.GetInt32(256);
        RadiusPacket request = RadiusDynamicAuthorization.BuildDisconnectRequest(
            identifier, userName, acctSessionId, nasAddress, framedIpAddress, secret);
        return SendAsync(client, nasAddress, request, secret, cancellationToken);
    }

    /// <inheritdoc />
    public Task<RadiusCoAResult> SendCoaAsync(
        RadiusClient client,
        IPAddress nasAddress,
        string? userName,
        string? acctSessionId,
        IPAddress? framedIpAddress,
        IReadOnlyList<RadiusAttribute> attributes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(nasAddress);
        ArgumentNullException.ThrowIfNull(attributes);

        if (!client.SupportsCoA)
            return Task.FromResult(RadiusCoAResult.Failure("该 NAS 客户端未启用 CoA 支持。"));

        string secret = ResolveSecret(client);
        byte identifier = (byte)RandomNumberGenerator.GetInt32(256);
        RadiusPacket request = RadiusDynamicAuthorization.BuildCoaRequest(
            identifier, userName, acctSessionId, nasAddress, framedIpAddress, attributes, secret);
        return SendAsync(client, nasAddress, request, secret, cancellationToken);
    }

    private static string ResolveSecret(RadiusClient client)
        => string.IsNullOrWhiteSpace(client.CoASharedSecret) ? client.SharedSecret : client.CoASharedSecret!;

    private async Task<RadiusCoAResult> SendAsync(
        RadiusClient client,
        IPAddress nasAddress,
        RadiusPacket request,
        string secret,
        CancellationToken cancellationToken)
    {
        int port = client.CoAPort > 0 ? client.CoAPort : RadiusDynamicAuthorization.DefaultPort;
        var endPoint = new IPEndPoint(nasAddress, port);
        byte[] requestBytes = request.Encode();

        using var udp = new UdpClient(nasAddress.AddressFamily);
        string lastError = "NAS 无响应。";

        for (int attempt = 1; attempt <= _attempts; attempt++)
        {
            try
            {
                await udp.SendAsync(requestBytes, endPoint, cancellationToken).ConfigureAwait(false);
            }
            catch (SocketException ex)
            {
                lastError = $"向 NAS 发送请求失败：{ex.Message}";
                continue;
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(_timeoutMilliseconds);
            try
            {
                while (true)
                {
                    UdpReceiveResult received = await udp.ReceiveAsync(timeoutCts.Token).ConfigureAwait(false);

                    RadiusPacket response;
                    try
                    {
                        response = RadiusPacketParser.Parse(received.Buffer);
                    }
                    catch (RadiusFormatException)
                    {
                        continue;
                    }

                    if (response.Identifier != request.Identifier)
                        continue;

                    if (!RadiusDynamicAuthorization.IsAck(response.Code) && !RadiusDynamicAuthorization.IsNak(response.Code))
                        continue;

                    if (!RadiusDynamicAuthorization.VerifyResponse(response, request, secret))
                    {
                        lastError = "NAS 响应认证器校验失败。";
                        continue;
                    }

                    return RadiusDynamicAuthorization.IsAck(response.Code)
                        ? RadiusCoAResult.Success(response.Code)
                        : RadiusCoAResult.Nak(response.Code, RadiusDynamicAuthorization.GetErrorCause(response));
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                lastError = "等待 NAS 响应超时。";
            }
        }

        return RadiusCoAResult.Failure(lastError);
    }
}
