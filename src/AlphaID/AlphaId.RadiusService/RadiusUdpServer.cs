using AlphaId.Radius;
using AlphaId.Radius.Authentication;
using Microsoft.Extensions.Options;
using System.Net;
using System.Net.Sockets;

namespace AlphaId.RadiusService;

/// <summary>
/// RADIUS UDP 服务器：监听认证端口（1812），接收 Access-Request，完成认证并回发 Accept/Reject。
/// </summary>
/// <remarks>
/// 报文生命周期：
/// 1. 接收 UDP 报文，解析为 <see cref="RadiusPacket"/>。
/// 2. 按来源 IP 解析 NAS 客户端，验证报文来源合法性。
/// 3. 提取认证上下文，分发给合适的 <see cref="IRadiusAuthenticator"/>。
/// 4. 根据结果构造 Access-Accept / Access-Reject 并回发。
/// </remarks>
public sealed class RadiusUdpServer(
    RadiusClientResolver clientResolver,
    IEnumerable<IRadiusAuthenticator> authenticators,
    IOptions<RadiusServerOptions> options,
    ILogger<RadiusUdpServer> logger) : BackgroundService
{
    private readonly RadiusServerOptions _options = options.Value;
    private readonly List<IRadiusAuthenticator> _authenticators = authenticators.ToList();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var udp = new UdpClient(new IPEndPoint(IPAddress.Parse(_options.ListenAddress), _options.AuthenticationPort));
        logger.LogInformation("RADIUS 服务器已启动，监听 {Address}:{Port}（认证）",
            _options.ListenAddress, _options.AuthenticationPort);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                UdpReceiveResult result = await udp.ReceiveAsync(stoppingToken);
                // 每个报文独立处理，避免相互阻塞；异常在此层兜底，不中断监听循环。
                _ = Task.Run(() => HandlePacketAsync(udp, result, stoppingToken), CancellationToken.None);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "RADIUS 服务器接收报文时发生异常");
            }
        }

        logger.LogInformation("RADIUS 服务器已停止");
    }

    private async Task HandlePacketAsync(UdpClient udp, UdpReceiveResult receiveResult, CancellationToken cancellationToken)
    {
        IPEndPoint remoteEndPoint = receiveResult.RemoteEndPoint;
        try
        {
            RadiusPacket request = RadiusPacketParser.Parse(receiveResult.Buffer);

            // 仅处理 Access-Request（认证）。计费后续版本支持。
            if (request.Code != RadiusCode.AccessRequest)
            {
                logger.LogDebug("忽略非 Access-Request 报文（Code={Code}）来自 {Remote}", request.Code, remoteEndPoint);
                return;
            }

            // 解析 NAS 客户端。
            RadiusClient? client = await clientResolver.ResolveAsync(remoteEndPoint.Address, cancellationToken);
            if (client == null)
            {
                logger.LogWarning("收到来自未注册客户端的报文：{Remote}，已丢弃", remoteEndPoint.Address);
                return;
            }

            // 构造认证上下文。
            var context = BuildAuthenticationContext(request, client);

            // 分发给合适的认证主体。
            IRadiusAuthenticator? authenticator = _authenticators.FirstOrDefault(a => a.CanHandle(context));
            RadiusAuthenticationResult authResult;
            if (authenticator == null)
            {
                authResult = RadiusAuthenticationResult.Fail("不支持的认证方式");
            }
            else
            {
                authResult = await authenticator.AuthenticateAsync(context, cancellationToken);
            }

            // 构造响应。
            RadiusPacket response = BuildResponse(request, client, authResult);
            byte[] responseBytes = response.Encode();
            await udp.SendAsync(responseBytes, remoteEndPoint, cancellationToken).ConfigureAwait(false);
        }
        catch (RadiusFormatException ex)
        {
            logger.LogWarning("来自 {Remote} 的报文格式非法：{Message}", remoteEndPoint, ex.Message);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "处理来自 {Remote} 的报文时发生异常", remoteEndPoint);
        }
    }

    private static RadiusAuthenticationContext BuildAuthenticationContext(RadiusPacket request, RadiusClient client)
    {
        // User-Name。
        string? userName = request.GetString(RadiusAttributeType.UserName);

        // PAP 密码：User-Password 属性经共享密钥解密。
        string? password = null;
        RadiusAttribute? userPassword = request.GetAttribute(RadiusAttributeType.UserPassword);
        if (userPassword != null)
        {
            password = RadiusAuthenticator.DecryptPassword(userPassword.Value, client.SharedSecret, request.Authenticator);
        }

        // MS-CHAPv2。
        byte[]? msChapChallenge = request.GetAttribute(RadiusAttributeType.MsChapChallenge)?.Value;
        byte[]? msChap2Response = request.GetAttribute(RadiusAttributeType.MsChap2Response)?.Value;

        return new RadiusAuthenticationContext
        {
            UserName = userName,
            Password = password,
            CallingStationId = request.GetString(RadiusAttributeType.CallingStationId),
            CalledStationId = request.GetString(RadiusAttributeType.CalledStationId),
            NasIdentifier = request.GetString(RadiusAttributeType.NasIdentifier),
            MsChapChallenge = msChapChallenge,
            MsChap2Response = msChap2Response,
        };
    }

    private static RadiusPacket BuildResponse(RadiusPacket request, RadiusClient client, RadiusAuthenticationResult authResult)
    {
        RadiusCode code = authResult.Succeeded ? RadiusCode.AccessAccept : RadiusCode.AccessReject;

        var attributes = new List<RadiusAttribute>();

        // 回复消息。
        if (authResult.ReplyMessage != null)
            attributes.Add(new RadiusAttribute(RadiusAttributeType.ReplyMessage, authResult.ReplyMessage));

        // MS-CHAPv2 成功/错误载荷。
        if (authResult.MsChapSuccess != null)
            attributes.Add(new RadiusAttribute(RadiusAttributeType.MsChapSuccess, authResult.MsChapSuccess));
        if (authResult.MsChapError != null)
            attributes.Add(new RadiusAttribute(RadiusAttributeType.MsChapError, authResult.MsChapError));

        // 计算响应认证器。
        byte[] responseAuthenticator = RadiusAuthenticator.ComputeResponse(
            code, request.Identifier, request.Authenticator, attributes, client.SharedSecret);

        return new RadiusPacket(code, request.Identifier, responseAuthenticator, attributes);
    }
}
