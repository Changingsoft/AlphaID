using AlphaId.Radius;
using AlphaId.Radius.Accounting;
using AlphaId.Radius.Authentication;
using AlphaId.Radius.Eap;
using AlphaId.Radius.Quota;
using AlphaId.RadiusService.Eap;
using AlphaId.RadiusService.Quota;
using Microsoft.Extensions.Options;
using System.Net;
using System.Net.Sockets;

namespace AlphaId.RadiusService;

/// <summary>
/// RADIUS UDP 服务器：监听认证端口（1812），接收 Access-Request，完成认证并回发 Accept/Reject/Challenge。
/// </summary>
/// <remarks>
/// 报文生命周期：
/// 1. 接收 UDP 报文，解析为 <see cref="RadiusPacket"/>。
/// 2. 按来源 IP 解析 NAS 客户端，验证报文来源合法性。
/// 3. 若含 EAP-Message 属性，走 EAP 多轮认证路径；否则分发到 <see cref="IRadiusAuthenticator"/> 单轮认证。
/// 4. 根据结果构造 Access-Accept / Access-Reject / Access-Challenge 并回发。
/// </remarks>
/// <remarks>
/// <para>
/// 认证依赖（<see cref="IRadiusClientResolver"/>、<see cref="IRadiusAuthenticator"/>、
/// <see cref="EapSessionManager"/>）为 scoped 生命周期，最终依赖 <c>DbContext</c>（非线程安全）。
/// 本服务为 singleton 常驻后台，且每报文以 <c>Task.Run</c> 并发处理，故不能直接注入这些
/// scoped 服务（否则并发请求会共享同一个 DbContext，触发「同一上下文上并发操作」异常）。
/// 正确做法：每个报文处理时通过 <see cref="IServiceScopeFactory"/> 创建独立 scope 解析依赖。
/// </para>
/// <para>
/// EAP 多轮认证的会话状态存于 singleton 的 <see cref="EapSessionStore"/>，其中的
/// <see cref="AlphaId.Radius.Eap.PeapStateMachine"/> 不依赖任何 scoped 服务，可跨 scope 安全复用；
/// 仅内层认证校验（末轮）使用 scoped 的 <see cref="IPasswordAuthenticator"/>，发生在当轮 scope 内，安全。
/// </para>
/// </remarks>
public sealed class RadiusUdpServer(
    IServiceScopeFactory scopeFactory,
    RadiusResponseCache responseCache,
    IOptions<RadiusServerOptions> options,
    ILogger<RadiusUdpServer> logger) : BackgroundService
{
    private readonly RadiusServerOptions _options = options.Value;
    private readonly IServiceScopeFactory _scopeFactory = scopeFactory;
    private readonly RadiusResponseCache _responseCache = responseCache;
    private UdpClient? _udp;

    /// <summary>
    /// 实际监听端点。默认取配置，测试可注入随机端口；在 <see cref="StartAsync"/> 前设置生效。
    /// </summary>
    public IPEndPoint? ListenEndPoint { get; set; }

    /// <summary>
    /// 服务器实际绑定的监听端点（绑定完成后回读）。
    /// </summary>
    /// <remarks>
    /// 当 <see cref="ListenEndPoint"/> 端口为 0 时，由操作系统分配空闲端口，绑定后通过本属性回读实际端口，
    /// 避免调用方自行抢占端口导致的竞争（详见测试中多实例并行场景）。
    /// </remarks>
    public IPEndPoint? ActualEndPoint { get; private set; }

    /// <summary>
    /// 在启动时同步完成 UDP 绑定并回读实际监听端口，确保 <see cref="StartAsync"/> 返回后
    /// <see cref="ActualEndPoint"/> 已可用，调用方可立即基于该端口发起请求。
    /// </summary>
    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        IPEndPoint endPoint = ListenEndPoint ?? new IPEndPoint(IPAddress.Parse(_options.ListenAddress), _options.AuthenticationPort);
        _udp = new UdpClient(endPoint);

        // 端口为 0 时由系统分配，绑定后回读实际端口供调用方使用。
        ActualEndPoint = (IPEndPoint)_udp.Client.LocalEndPoint!;
        logger.LogInformation("RADIUS 服务器已启动，监听 {Address}:{Port}（认证）",
            ActualEndPoint.Address, ActualEndPoint.Port);

        await base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var udp = _udp ?? throw new InvalidOperationException("服务器尚未启动，UDP 客户端未初始化。");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                UdpReceiveResult result = await udp.ReceiveAsync(stoppingToken);
                // 每个报文独立处理，避免相互阻塞；异常在此层兜底，不中断监听循环。
                // HandlePacketAsync 内部已用 try/catch 兜住所有异常（含 DI 解析失败），
                // 这里再套一层兜底，确保任何漏网异常都被记录而非成为未观察异常。
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await HandlePacketAsync(udp, result, stoppingToken);
                    }
                    catch (Exception ex)
                    {
                        logger.LogError(ex, "处理来自 {Remote} 的报文时发生未捕获异常", result.RemoteEndPoint);
                    }
                }, CancellationToken.None);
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
            // 每个报文创建独立 DI scope，解析 scoped 认证依赖（含 DbContext），处理完毕即释放，
            // 避免并发请求共享同一个 scoped DbContext 导致线程安全问题。
            // 注意：scope 创建与依赖解析也必须在 try 内，否则 DI 解析失败会逃逸为未观察异常。
            await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
            var clientResolver = scope.ServiceProvider.GetRequiredService<IRadiusClientResolver>();
            var authenticators = scope.ServiceProvider.GetServices<IRadiusAuthenticator>().ToList();
            var eapSessionManager = scope.ServiceProvider.GetRequiredService<EapSessionManager>();
            var authLogStore = scope.ServiceProvider.GetRequiredService<Accounting.IRadiusAuthLogStore>();
            var authSessionStore = scope.ServiceProvider.GetRequiredService<Accounting.IRadiusAuthSessionStore>();
            var subjectResolver = scope.ServiceProvider.GetRequiredService<Accounting.IRadiusSubjectResolver>();
            var quotaEvaluator = scope.ServiceProvider.GetRequiredService<IRadiusQuotaEvaluator>();

            RadiusPacket request = RadiusPacketParser.Parse(receiveResult.Buffer);

            // 收到报文即记录（Debug 级别），便于观察「收到什么数据包」。
            logger.LogDebug("收到 RADIUS 报文（{Packet}）来自 {Remote}，原始 {Length} 字节",
                RadiusPacketLogFormatter.Format(request), remoteEndPoint, receiveResult.Buffer.Length);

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

            // EAP 多轮认证路径（PEAP 等）。
            if (EapSessionManager.IsEapRequest(request))
            {
                if (!VerifyRequestMessageAuthenticator(request, client))
                {
                    logger.LogWarning("来自 {Remote} 的 EAP 报文 Message-Authenticator 校验失败，已丢弃", remoteEndPoint);
                    return;
                }

                // 按客户端允许的认证方法拦截：EAP 当前只实现 PEAP，未勾选则直接拒绝。
                if ((client.AllowedAuthenticationMethods & RadiusAuthenticationMethodFlags.Peap) == 0)
                {
                    logger.LogDebug("客户端 {Client}（{Ip}）未允许 PEAP，对来自 {Remote} 的 EAP 请求直接拒绝",
                        client.Name, client.IpAddress, remoteEndPoint);

                    var rejectAttributes = new List<RadiusAttribute>();
                    byte[] eapFailure = EapMessage.Build(EapMessage.CodeFailure, 0);
                    rejectAttributes.AddRange(EapMessage.SplitIntoAttributes(eapFailure));
                    RadiusPacket rejectResponse = BuildEapResponse(RadiusCode.AccessReject, request, rejectAttributes, client.SharedSecret);
                    logger.LogDebug("发送 RADIUS 报文（{Packet}）至 {Remote}",
                        RadiusPacketLogFormatter.Format(rejectResponse), remoteEndPoint);
                    await udp.SendAsync(rejectResponse.Encode(), remoteEndPoint, cancellationToken).ConfigureAwait(false);
                    return;
                }

                await HandleEapPacketAsync(udp, request, client, remoteEndPoint, eapSessionManager, authLogStore, authSessionStore, subjectResolver, quotaEvaluator, cancellationToken);
                return;
            }

            // 单轮认证路径（PAP / MS-CHAPv2 / MAB）。
            // 请求重传去重（RFC 2865 §2.5）：以 (来源 IP:源端口, Identifier, Request Authenticator)
            // 为指纹，命中缓存则直接重发首次响应，避免重复执行认证副作用。
            string fingerprint = RadiusResponseCache.BuildFingerprint(
                remoteEndPoint.Address, remoteEndPoint.Port, request.Identifier, request.Authenticator);

            byte[]? cachedResponse = _responseCache.TryGet(fingerprint);
            if (cachedResponse != null)
            {
                logger.LogDebug("命中响应缓存，直接重发（去重）来自 {Remote} 的重传请求", remoteEndPoint);
                await udp.SendAsync(cachedResponse, remoteEndPoint, cancellationToken).ConfigureAwait(false);
                return;
            }

            var context = BuildAuthenticationContext(request, client);
            IRadiusAuthenticator? authenticator = authenticators.FirstOrDefault(a => a.CanHandle(context));
            RadiusAuthenticationMethod authMethod = ResolveAuthMethod(authenticator);
            RadiusAuthenticationResult authResult;
            if (authenticator == null)
            {
                logger.LogDebug("来自 {Remote} 的请求未匹配任何认证主体（User-Name={UserName}），拒绝",
                    remoteEndPoint, context.UserName);
                authResult = RadiusAuthenticationResult.Fail("不支持的认证方式");
            }
            else
            {
                logger.LogDebug("来自 {Remote} 的请求匹配认证主体 {Authenticator}（User-Name={UserName}）",
                    remoteEndPoint, authenticator.GetType().Name, context.UserName);

                // 按客户端允许的认证方法做前置拦截：该方法未被勾选时直接拒绝，
                // 使界面上「允许的认证方法」成为真正的策略控制。
                // 判定依据是请求内容（与各认证主体的 CanHandle 逻辑一致），
                // 而非认证主体的具体类型，从而与自定义/测试认证器解耦。
                RadiusAuthenticationMethodFlags flag = ResolveAuthMethodFlag(context);
                if (flag != RadiusAuthenticationMethodFlags.None && (client.AllowedAuthenticationMethods & flag) == 0)
                {
                    logger.LogDebug("客户端 {Client} 未允许认证方法 {Flag}，拒绝来自 {Remote} 的请求",
                        client.Name, flag, remoteEndPoint);
                    authResult = RadiusAuthenticationResult.Fail("该客户端不允许此认证方式");
                }
                else
                {
                    authResult = await authenticator.AuthenticateAsync(context, cancellationToken);
                    logger.LogDebug("认证结果：{Result}（User-Name={UserName}，方法={Method}）",
                        authResult.Succeeded ? "成功" : "失败", context.UserName, authMethod);
                }
            }

            // 配额判定：必须在凭证校验通过之后做，避免向未通过认证的请求泄露策略状态。
            string? subjectId = null;
            IReadOnlyList<RadiusAttribute>? policyAttributes = null;
            string? quotaRejectMessage = null;
            if (authResult.Succeeded)
            {
                subjectId = await subjectResolver.ResolveAsync(authMethod, context.UserName, context.CallingStationId, cancellationToken);
                RadiusQuotaOutcome quotaOutcome = await quotaEvaluator.EvaluateAsync(client, subjectId, cancellationToken);
                if (quotaOutcome.Allowed)
                {
                    policyAttributes = quotaOutcome.Attributes;
                }
                else
                {
                    quotaRejectMessage = quotaOutcome.ReplyMessage ?? "用量已超出配额";
                    logger.LogInformation("用户 {UserName}（主体 {SubjectId}）用量超出配额，拒绝接入，NAS={Client}",
                        context.UserName, subjectId, client.Name);
                }
            }

            // 认证准入（并发终端上限）：通过则创建认证会话名额预留并返回下发给 NAS 的 Class。
            string? authClass = null;
            if (authResult.Succeeded && quotaRejectMessage == null)
            {
                Accounting.RadiusAuthAdmission admission = await authSessionStore.AdmitAsync(
                    client,
                    authMethod,
                    context.UserName,
                    context.CallingStationId,
                    subjectId,
                    cancellationToken);
                if (admission.Allowed)
                {
                    authClass = admission.AuthClass;
                }
                else
                {
                    quotaRejectMessage = admission.RejectMessage ?? "并发终端数已达上限。";
                    logger.LogInformation("用户 {UserName}（主体 {SubjectId}）准入被拒绝：{Reason}，NAS={Client}",
                        context.UserName, subjectId, quotaRejectMessage, client.Name);
                }
            }

            bool allowed = authResult.Succeeded && quotaRejectMessage == null;

            // 记录认证日志（每次真实执行认证落一条，重传命中缓存不会走到这里）。
            // 凭证通过但配额/准入拒绝时记为失败，失败原因区分具体拒绝原因与凭证错误。
            await authLogStore.RecordAsync(
                authMethod,
                client,
                remoteEndPoint.Address,
                context.UserName,
                context.CallingStationId,
                allowed,
                allowed ? null : quotaRejectMessage ?? authResult.ReplyMessage,
                cancellationToken);

            // 构造响应并缓存，供重传请求直接复用。
            RadiusPacket response = BuildResponse(request, client, authResult, allowed, authClass, policyAttributes, quotaRejectMessage);
            byte[] responseBytes = response.Encode();
            _responseCache.Store(fingerprint, responseBytes);
            logger.LogDebug("发送 RADIUS 报文（{Packet}）至 {Remote}",
                RadiusPacketLogFormatter.Format(response), remoteEndPoint);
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

    private async Task HandleEapPacketAsync(UdpClient udp, RadiusPacket request, RadiusClient client, IPEndPoint remoteEndPoint, EapSessionManager eapSessionManager, Accounting.IRadiusAuthLogStore authLogStore, Accounting.IRadiusAuthSessionStore authSessionStore, Accounting.IRadiusSubjectResolver subjectResolver, IRadiusQuotaEvaluator quotaEvaluator, CancellationToken cancellationToken)
    {
        // 请求重传去重（RFC 2865 §2.5）：EAP 状态机对重复驱动是非幂等的（TLS 有状态、
        // 内层 MS-CHAPv2 每次随机生成新挑战），故须在驱动状态机之前先查响应缓存，
        // 命中则原样重发首次响应序列，避免重复推进状态机破坏会话一致性。
        string fingerprint = RadiusResponseCache.BuildFingerprint(
            remoteEndPoint.Address, remoteEndPoint.Port, request.Identifier, request.Authenticator);

        IReadOnlyList<byte[]>? cachedResponses = _responseCache.TryGetSequence(fingerprint);
        if (cachedResponses != null)
        {
            logger.LogDebug("命中响应缓存，直接重发 EAP 响应序列（去重）来自 {Remote} 的重传请求", remoteEndPoint);
            foreach (byte[] cachedResponse in cachedResponses)
                await udp.SendAsync(cachedResponse, remoteEndPoint, cancellationToken).ConfigureAwait(false);
            return;
        }

        EapRoundResult result = await eapSessionManager.ProcessAsync(request, client, remoteEndPoint.Address, cancellationToken);

        if (result.Kind == EapRoundKind.Challenge)
        {
            logger.LogDebug("EAP 多轮认证（PEAP）中间轮：对来自 {Remote} 的请求返回 Access-Challenge（分片 {FragmentCount} 片）",
                remoteEndPoint, PeapFragmentation.Fragment(result.EapMessage!).Count);

            // Access-Challenge + EAP-Message + State。
            // 当 PEAP TLS 数据超过单报文承载能力时，按 RFC 2716 拆成多个 Access-Challenge 分片逐个发送。
            byte[] eapMessage = result.EapMessage!;
            IReadOnlyList<byte[]> fragments = PeapFragmentation.Fragment(eapMessage);

            var responseBytesList = new List<byte[]>(fragments.Count);
            foreach (byte[] fragment in fragments)
            {
                var attributes = new List<RadiusAttribute>();
                attributes.AddRange(EapMessage.SplitIntoAttributes(fragment));
                attributes.Add(new RadiusAttribute(RadiusAttributeType.State, result.State!));
                RadiusPacket response = BuildEapResponse(RadiusCode.AccessChallenge, request, attributes, client.SharedSecret);

                byte[] responseBytes = response.Encode();
                responseBytesList.Add(responseBytes);
                logger.LogDebug("发送 RADIUS 报文（{Packet}）至 {Remote}",
                    RadiusPacketLogFormatter.Format(response), remoteEndPoint);
                await udp.SendAsync(responseBytes, remoteEndPoint, cancellationToken).ConfigureAwait(false);
            }

            // 缓存完整分片序列，供重传请求原样重发。
            _responseCache.Store(fingerprint, responseBytesList);
        }
        else
        {
            // 最终：Access-Accept（EAP-Success）或 Access-Reject（EAP-Failure）。
            var authResult = result.FinalResult!;
            string? eapUserName = GetEapUserName(request);
            string? callingStationId = request.GetString(RadiusAttributeType.CallingStationId);
            logger.LogDebug("EAP 多轮认证（PEAP）最终轮：{Result}（User-Name={UserName}）",
                authResult.Succeeded ? "成功" : "失败", eapUserName);

            // 配额判定：内层凭证校验通过后再做。
            string? subjectId = null;
            IReadOnlyList<RadiusAttribute>? policyAttributes = null;
            string? quotaRejectMessage = null;
            if (authResult.Succeeded)
            {
                subjectId = await subjectResolver.ResolveAsync(RadiusAuthenticationMethod.Peap, eapUserName, callingStationId, cancellationToken);
                RadiusQuotaOutcome quotaOutcome = await quotaEvaluator.EvaluateAsync(client, subjectId, cancellationToken);
                if (quotaOutcome.Allowed)
                {
                    policyAttributes = quotaOutcome.Attributes;
                }
                else
                {
                    quotaRejectMessage = quotaOutcome.ReplyMessage ?? "用量已超出配额";
                    logger.LogInformation("用户 {UserName}（主体 {SubjectId}）用量超出配额，拒绝接入，NAS={Client}",
                        eapUserName, subjectId, client.Name);
                }
            }

            // 认证准入（并发终端上限）：通过则创建认证会话名额预留并返回下发给 NAS 的 Class。
            string? authClass = null;
            if (authResult.Succeeded && quotaRejectMessage == null)
            {
                Accounting.RadiusAuthAdmission admission = await authSessionStore.AdmitAsync(
                    client,
                    RadiusAuthenticationMethod.Peap,
                    eapUserName,
                    callingStationId,
                    subjectId,
                    cancellationToken);
                if (admission.Allowed)
                {
                    authClass = admission.AuthClass;
                }
                else
                {
                    quotaRejectMessage = admission.RejectMessage ?? "并发终端数已达上限。";
                    logger.LogInformation("用户 {UserName}（主体 {SubjectId}）准入被拒绝：{Reason}，NAS={Client}",
                        eapUserName, subjectId, quotaRejectMessage, client.Name);
                }
            }

            bool allowed = authResult.Succeeded && quotaRejectMessage == null;
            var attributes = new List<RadiusAttribute>();

            // 记录认证日志（PEAP 最终轮，每次真实执行认证落一条）。
            await authLogStore.RecordAsync(
                RadiusAuthenticationMethod.Peap,
                client,
                remoteEndPoint.Address,
                eapUserName,
                callingStationId,
                allowed,
                allowed ? null : quotaRejectMessage ?? authResult.ReplyMessage,
                cancellationToken);

            // EAP 最终消息（Success/Failure）。
            byte[] eapFinal = allowed
                ? EapMessage.Build(EapMessage.CodeSuccess, 0)
                : EapMessage.Build(EapMessage.CodeFailure, 0);
            attributes.AddRange(EapMessage.SplitIntoAttributes(eapFinal));

            // 放行时下发 Class（后续计费报文回传关联）与策略/准入附加属性。
            if (allowed)
            {
                attributes.Add(new RadiusAttribute(RadiusAttributeType.Class, authClass!));
                AddAcctInterimInterval(attributes);
                if (policyAttributes != null)
                    attributes.AddRange(policyAttributes);
                AddMppeKeyAttributes(attributes, authResult, request, client.SharedSecret);
            }
            else if (quotaRejectMessage != null)
            {
                attributes.Add(new RadiusAttribute(RadiusAttributeType.ReplyMessage, quotaRejectMessage));
            }

            RadiusCode code = allowed ? RadiusCode.AccessAccept : RadiusCode.AccessReject;
            RadiusPacket response = BuildEapResponse(code, request, attributes, client.SharedSecret);

            byte[] responseBytes = response.Encode();
            // 最终轮同样缓存，供重传请求重发（避免重复执行内层认证副作用）。
            _responseCache.Store(fingerprint, responseBytes);
            logger.LogDebug("发送 RADIUS 报文（{Packet}）至 {Remote}",
                RadiusPacketLogFormatter.Format(response), remoteEndPoint);
            await udp.SendAsync(responseBytes, remoteEndPoint, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 校验 EAP Access-Request 中的 Message-Authenticator（RFC 3579 §3.3）。
    /// </summary>
    /// <remarks>
    /// RFC 3579 §3.3 规定：任何包含 EAP-Message 属性的 RADIUS 报文（Access-Request/Accept/Reject/Challenge）
    /// 都必须携带 Message-Authenticator 属性，接收方必须校验其正确性，校验失败必须静默丢弃。
    /// 因此这里对缺失 Message-Authenticator 的 EAP 请求一律拒绝，不再对首轮放宽。
    /// </remarks>
    private static bool VerifyRequestMessageAuthenticator(RadiusPacket request, RadiusClient client)
    {
        RadiusAttribute? messageAuth = request.GetAttribute(RadiusAttributeType.MessageAuthenticator);
        if (messageAuth == null)
            return false; // RFC 3579 §3.3：含 EAP-Message 的报文必须带 Message-Authenticator。

        return RadiusAuthenticator.VerifyMessageAuthenticator(
            request.Code,
            request.Identifier,
            request.Authenticator,
            request.Attributes,
            client.SharedSecret,
            messageAuth.Value);
    }

    /// <summary>
    /// 构造携带 Message-Authenticator 的 EAP 响应报文（RFC 3579 强制要求）。
    /// </summary>
    private static RadiusPacket BuildEapResponse(RadiusCode code, RadiusPacket request, List<RadiusAttribute> attributes, string sharedSecret)
    {
        // 先追加占位的 Message-Authenticator 属性（16 字节零值），用于计算。
        var messageAuth = new RadiusAttribute(RadiusAttributeType.MessageAuthenticator, new byte[RadiusAuthenticator.Length]);
        attributes.Add(messageAuth);

        // 计算 Message-Authenticator 值并填充。
        byte[] messageAuthValue = RadiusAuthenticator.ComputeMessageAuthenticator(
            code, request.Identifier, request.Authenticator, attributes, sharedSecret);

        int index = attributes.IndexOf(messageAuth);
        attributes[index] = new RadiusAttribute(RadiusAttributeType.MessageAuthenticator, messageAuthValue);

        // 计算响应认证器（基于含 Message-Authenticator 的完整属性集）。
        byte[] authenticator = RadiusAuthenticator.ComputeResponse(
            code, request.Identifier, request.Authenticator, attributes, sharedSecret);

        return new RadiusPacket(code, request.Identifier, authenticator, attributes);
    }

    /// <summary>
    /// 根据认证主体类型判定认证方式（用于认证日志的 AuthMethod 字段）。
    /// </summary>
    private static RadiusAuthenticationMethod ResolveAuthMethod(IRadiusAuthenticator? authenticator) => authenticator switch
    {
        PapAuthenticator => RadiusAuthenticationMethod.Pap,
        MsChapV2Authenticator => RadiusAuthenticationMethod.MsChapV2,
        MacAuthenticator => RadiusAuthenticationMethod.Mab,
        _ => RadiusAuthenticationMethod.Unknown,
    };

    /// <summary>
    /// 根据认证请求内容判定对应的认证方法标志位（用于按客户端允许的方法做拦截）。
    /// </summary>
    /// <remarks>
    /// 判定依据与各认证主体的 <c>CanHandle</c> 一致：MAB 优先（含「用户名与密码都是同一个 MAC」的
    /// PAP 式 MAB），其次 PAP、MS-CHAPv2。MAB 必须排在最前，否则消费级 AP 的 MAB 请求
    /// 会被误判成 PAP，进而按 PAP 去比对客户端策略而被拒。
    /// </remarks>
    private static RadiusAuthenticationMethodFlags ResolveAuthMethodFlag(RadiusAuthenticationContext context)
    {
        if (MacAuthenticator.IsMacAuthentication(context))
            return RadiusAuthenticationMethodFlags.Mab;

        if (!string.IsNullOrEmpty(context.UserName) && context.Password != null)
            return RadiusAuthenticationMethodFlags.Pap;

        if (!string.IsNullOrEmpty(context.UserName) && context.MsChap2Response != null)
            return RadiusAuthenticationMethodFlags.MsChapV2;

        return RadiusAuthenticationMethodFlags.None;
    }

    /// <summary>
    /// 提取 EAP 请求中的用户名（User-Name 属性），用于认证日志。
    /// </summary>
    private static string? GetEapUserName(RadiusPacket request)
        => request.GetString(RadiusAttributeType.UserName);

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

        // MS-CHAPv2：MS-CHAP 属性经 Vendor-Specific（type 26，Vendor-Id=311）承载，需从 VSA 中提取。
        byte[]? msChapChallenge = ExtractMsChapVendorValue(request, MsChapVendorTypes.MsChapChallenge);
        byte[]? msChap2Response = ExtractMsChapVendorValue(request, MsChapVendorTypes.MsChap2Response);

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

    private RadiusPacket BuildResponse(
        RadiusPacket request,
        RadiusClient client,
        RadiusAuthenticationResult authResult,
        bool allowed,
        string? authClass,
        IReadOnlyList<RadiusAttribute>? policyAttributes,
        string? quotaRejectMessage)
    {
        RadiusCode code = allowed ? RadiusCode.AccessAccept : RadiusCode.AccessReject;

        var attributes = new List<RadiusAttribute>();

        // 放行时下发 Class 属性，承载本次认证的会话标识；NAS 会在后续 Accounting-Request
        // 中按 RFC 2865 §5.25 原样回传该 Class，从而把计费记录关联到本次认证。
        // 同时下发策略附加属性（Session-Timeout 兜底、超限后的限速 / 仅留认证页属性）。
        if (allowed && authClass != null)
        {
            attributes.Add(new RadiusAttribute(RadiusAttributeType.Class, authClass));
            AddAcctInterimInterval(attributes);
            if (policyAttributes != null)
                attributes.AddRange(policyAttributes);
            AddMppeKeyAttributes(attributes, authResult, request, client.SharedSecret);
        }

        // 回复消息：凭证失败 / 客户端策略拒绝用认证结果消息，配额拒绝用配额消息。
        string? replyMessage = quotaRejectMessage ?? authResult.ReplyMessage;
        if (replyMessage != null)
            attributes.Add(new RadiusAttribute(RadiusAttributeType.ReplyMessage, replyMessage));

        // MS-CHAPv2 成功载荷仅在放行时下发（经 Vendor-Specific，Vendor-Id=311 承载）。
        if (allowed && authResult.MsChapSuccess != null)
            attributes.Add(BuildMsChapVendorAttribute(MsChapVendorTypes.MsChapSuccess, authResult.MsChapSuccess));

        // 计算响应认证器。
        byte[] responseAuthenticator = RadiusAuthenticator.ComputeResponse(
            code, request.Identifier, request.Authenticator, attributes, client.SharedSecret);

        return new RadiusPacket(code, request.Identifier, responseAuthenticator, attributes);
    }

    /// <summary>
    /// 认证成功时，若配置了计费更新间隔，则下发 Acct-Interim-Interval 属性（RFC 2869 §5.28），
    /// 指示 NAS 按该周期（秒）上报 Interim-Update 计费报文。
    /// </summary>
    private void AddAcctInterimInterval(List<RadiusAttribute> attributes)
    {
        int interval = _options.AccountingInterimIntervalSeconds;
        if (interval <= 0)
            return;

        // Acct-Interim-Interval 为 4 字节大端无符号整数（RFC 2869 §5.28）。
        attributes.Add(new RadiusAttribute(RadiusAttributeType.AcctInterimInterval,
        [
            (byte)(interval >> 24),
            (byte)(interval >> 16),
            (byte)(interval >> 8),
            (byte)interval,
        ]));
    }

    /// <summary>
    /// 从报文中提取 Microsoft Vendor-Specific 属性的指定 Vendor-Type 子属性值。
    /// </summary>
    /// <remarks>
    /// 遍历报文所有 Type=26 属性，解析其 Vendor-Id（须为 311）与子属性，返回首个匹配的 Vendor-Type 值。
    /// </remarks>
    private static byte[]? ExtractMsChapVendorValue(RadiusPacket request, byte vendorType)
    {
        foreach (RadiusAttribute attribute in request.GetAttributes(RadiusAttributeType.VendorSpecific))
        {
            VendorSpecificAttribute vsa = VendorSpecificAttribute.Parse(attribute.Value);
            if (vsa.VendorId != VendorSpecificAttribute.MicrosoftVendorId)
                continue;

            byte[]? value = vsa.Get(vendorType);
            if (value != null)
                return value;
        }
        return null;
    }

    /// <summary>
    /// 构建一个承载 MS-CHAP 子属性的 Vendor-Specific 属性（Type=26，Vendor-Id=311）。
    /// </summary>
    private static RadiusAttribute BuildMsChapVendorAttribute(byte vendorType, byte[] value)
        => VendorSpecificAttribute.Create(VendorSpecificAttribute.MicrosoftVendorId, vendorType, value).ToRadiusAttribute();

    /// <summary>
    /// 认证成功且携带 MS-MPPE 密钥时，加密并追加 MS-MPPE-Send-Key / MS-MPPE-Recv-Key 属性。
    /// </summary>
    /// <remarks>
    /// WPA/WPA2-Enterprise（EAP-MSCHAPv2）依赖这两个密钥（RFC 2548 Vendor-Type 16/17）派生 PMK；
    /// 缺失会导致客户端在 EAP 认证成功后仍无法完成 WPA 握手、报「连接失败」。
    /// </remarks>
    private static void AddMppeKeyAttributes(List<RadiusAttribute> attributes,
        RadiusAuthenticationResult authResult,
        RadiusPacket request,
        string sharedSecret)
    {
        if (authResult.MppeSendKey != null)
        {
            byte[] sendKeyEnc = RadiusAuthenticator.EncryptMppeKey(authResult.MppeSendKey, sharedSecret, request.Authenticator);
            attributes.Add(BuildMsChapVendorAttribute(MsChapVendorTypes.MsMppeSendKey, sendKeyEnc));
        }

        if (authResult.MppeRecvKey != null)
        {
            byte[] recvKeyEnc = RadiusAuthenticator.EncryptMppeKey(authResult.MppeRecvKey, sharedSecret, request.Authenticator);
            attributes.Add(BuildMsChapVendorAttribute(MsChapVendorTypes.MsMppeRecvKey, recvKeyEnc));
        }
    }

    public override void Dispose()
    {
        _udp?.Dispose();
        _udp = null;
        base.Dispose();
    }
}
