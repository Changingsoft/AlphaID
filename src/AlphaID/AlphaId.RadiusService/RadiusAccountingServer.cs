using AlphaId.Radius;
using AlphaId.Radius.Accounting;
using AlphaId.RadiusService.Accounting;
using Microsoft.Extensions.Options;
using System.Net;
using System.Net.Sockets;

namespace AlphaId.RadiusService;

/// <summary>
/// RADIUS 计费（Accounting）UDP 服务器：监听计费端口（1813），接收 Accounting-Request，
/// 校验认证器后分发到 <see cref="IRadiusAccountingStore"/>，并回发 Accounting-Response。
/// </summary>
/// <remarks>
/// <para>
/// Accounting-Request 生命周期（RFC 2866）：
/// 1. 接收 UDP 报文，解析为 <see cref="RadiusPacket"/>，仅处理 Accounting-Request。
/// 2. 按来源 IP 解析 NAS 客户端，验证报文来源合法性。
/// 3. 校验 Accounting-Request 认证器（RFC 2866 §3：整包 MD5，认证器字段置零）。
/// 4. 解析计费上下文（<see cref="RadiusAccountingRequest"/>），分发到计费存储。
/// 5. 构造 Accounting-Response（回显请求 Identifier 与 Authenticator）并回发。
/// </para>
/// <para>
/// 与认证服务器 <see cref="RadiusUdpServer"/> 一样，计费存储为 scoped 生命周期
/// （最终依赖 DbContext），故每报文通过 <see cref="IServiceScopeFactory"/> 创建独立 scope。
/// </para>
/// </remarks>
public sealed class RadiusAccountingServer(
    IServiceScopeFactory scopeFactory,
    RadiusResponseCache responseCache,
    IOptions<RadiusServerOptions> options,
    ILogger<RadiusAccountingServer> logger) : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory = scopeFactory;
    private readonly RadiusResponseCache _responseCache = responseCache;
    private readonly RadiusServerOptions _options = options.Value;
    private UdpClient? _udp;

    /// <summary>
    /// 实际监听端点。默认取配置，测试可注入随机端口；在 <see cref="StartAsync"/> 前设置生效。
    /// </summary>
    public IPEndPoint? ListenEndPoint { get; set; }

    /// <summary>
    /// 服务器实际绑定的监听端点（绑定完成后回读）。
    /// </summary>
    public IPEndPoint? ActualEndPoint { get; private set; }

    /// <summary>
    /// 在启动时同步完成 UDP 绑定并回读实际监听端口，确保 <see cref="StartAsync"/> 返回后
    /// <see cref="ActualEndPoint"/> 已可用。
    /// </summary>
    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        IPEndPoint endPoint = ListenEndPoint ?? new IPEndPoint(IPAddress.Parse(_options.ListenAddress), _options.AccountingPort);
        _udp = new UdpClient(endPoint);
        ActualEndPoint = (IPEndPoint)_udp.Client.LocalEndPoint!;
        logger.LogInformation("RADIUS 计费服务器已启动，监听 {Address}:{Port}（计费）",
            ActualEndPoint.Address, ActualEndPoint.Port);

        await base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var udp = _udp ?? throw new InvalidOperationException("计费服务器尚未启动，UDP 客户端未初始化。");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                UdpReceiveResult result = await udp.ReceiveAsync(stoppingToken);
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await HandlePacketAsync(udp, result, stoppingToken);
                    }
                    catch (Exception ex)
                    {
                        logger.LogError(ex, "处理来自 {Remote} 的计费报文时发生未捕获异常", result.RemoteEndPoint);
                    }
                }, CancellationToken.None);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "RADIUS 计费服务器接收报文时发生异常");
            }
        }

        logger.LogInformation("RADIUS 计费服务器已停止");
    }

    private async Task HandlePacketAsync(UdpClient udp, UdpReceiveResult receiveResult, CancellationToken cancellationToken)
    {
        IPEndPoint remoteEndPoint = receiveResult.RemoteEndPoint;

        try
        {
            // scope 创建与依赖解析也必须在 try 内，否则 DI 解析失败会逃逸为未观察异常。
            await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
            var clientResolver = scope.ServiceProvider.GetRequiredService<IRadiusClientResolver>();
            var accountingStore = scope.ServiceProvider.GetRequiredService<IRadiusAccountingStore>();

            RadiusPacket request = RadiusPacketParser.Parse(receiveResult.Buffer);

            // 收到报文即记录（Debug 级别），便于观察「收到什么计费数据包」。
            logger.LogDebug("收到 RADIUS 计费报文（{Packet}）来自 {Remote}，原始 {Length} 字节",
                RadiusPacketLogFormatter.Format(request), remoteEndPoint, receiveResult.Buffer.Length);

            if (request.Code != RadiusCode.AccountingRequest)
            {
                logger.LogDebug("忽略非 Accounting-Request 报文（Code={Code}）来自 {Remote}", request.Code, remoteEndPoint);
                return;
            }

            // 请求重传去重（RFC 2866 §2.2，同 RFC 2865 §2.5）：Accounting-Request 重传须保持
            // 相同 Identifier 与 Authenticator，以指纹命中缓存直接重发首次响应，避免重复记账。
            string fingerprint = RadiusResponseCache.BuildFingerprint(
                remoteEndPoint.Address, remoteEndPoint.Port, request.Identifier, request.Authenticator);

            byte[]? cachedResponse = _responseCache.TryGet(fingerprint);
            if (cachedResponse != null)
            {
                logger.LogDebug("命中计费响应缓存，直接重发（去重）来自 {Remote} 的重传请求", remoteEndPoint);
                await udp.SendAsync(cachedResponse, remoteEndPoint, cancellationToken).ConfigureAwait(false);
                return;
            }

            // 解析 NAS 客户端。
            RadiusClient? client = await clientResolver.ResolveAsync(remoteEndPoint.Address, cancellationToken);
            if (client == null)
            {
                logger.LogWarning("收到来自未注册客户端的计费报文：{Remote}，已丢弃", remoteEndPoint.Address);
                return;
            }

            // 校验 Accounting-Request 认证器（RFC 2866 §3）。
            if (!RadiusAuthenticator.VerifyAccountingRequest(
                    request.Identifier, request.Attributes, client.SharedSecret, request.Authenticator))
            {
                logger.LogWarning("来自 {Remote} 的 Accounting-Request 认证器校验失败，已丢弃", remoteEndPoint);
                return;
            }

            // 解析并分发计费记录。
            RadiusAccountingRequest accountingRequest = RadiusAccountingRequest.Parse(request);
            logger.LogDebug("记录计费事件：状态={Status}，会话={SessionId}，来源 {Remote}",
                accountingRequest.StatusType, accountingRequest.SessionId, remoteEndPoint);
            await accountingStore.RecordAsync(accountingRequest, client, remoteEndPoint.Address, cancellationToken);

            // 构造 Accounting-Response：回显请求 Identifier，认证器按 RFC 2866 §4.1 以请求认证器为输入计算 MD5。
            var response = new RadiusPacket(
                RadiusCode.AccountingResponse,
                request.Identifier,
                RadiusAuthenticator.ComputeAccountingResponse(request.Identifier, request.Authenticator, client.SharedSecret));

            byte[] responseBytes = response.Encode();
            _responseCache.Store(fingerprint, responseBytes);
            logger.LogDebug("发送 RADIUS 计费响应（{Packet}）至 {Remote}",
                RadiusPacketLogFormatter.Format(response), remoteEndPoint);
            await udp.SendAsync(responseBytes, remoteEndPoint, cancellationToken).ConfigureAwait(false);
        }
        catch (RadiusFormatException ex)
        {
            logger.LogWarning("来自 {Remote} 的计费报文格式非法：{Message}", remoteEndPoint, ex.Message);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "处理来自 {Remote} 的计费报文时发生异常", remoteEndPoint);
        }
    }

    public override void Dispose()
    {
        _udp?.Dispose();
        _udp = null;
        base.Dispose();
    }
}
