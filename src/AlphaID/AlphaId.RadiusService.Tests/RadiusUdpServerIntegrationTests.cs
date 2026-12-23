using AlphaId.Radius;
using AlphaId.Radius.Accounting;
using AlphaId.Radius.Authentication;
using AlphaId.RadiusService.Accounting;
using AlphaId.RadiusService.Security;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;

namespace AlphaId.RadiusService.Tests;

/// <summary>
/// 真实 UDP 传输层联调测试：启动真实 <see cref="RadiusUdpServer"/>（监听回环 UDP 端口），
/// 用真实 <see cref="UdpClient"/> 驱动的模拟 NAS（<see cref="UdpRadiusTransport"/> + <see cref="PeapNasTlsDriver"/>）
/// 完成一次完整的 PEAP/MS-CHAPv2 认证，验证报文经 UDP 往返、EAP-Message 分片重组、State 令牌、
/// Message-Authenticator 与 Response Authenticator 校验，最终收到 Access-Accept。
/// </summary>
public sealed class RadiusUdpServerIntegrationTests
{
    private const string SharedSecret = "testing123";

    private sealed class TestCertificateProvider : ICertificateProvider
    {
        private readonly X509Certificate2 _certificate = CreateSelfSigned();

        public Task<X509Certificate2> GetServerCertificateAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(_certificate);

        private static X509Certificate2 CreateSelfSigned()
        {
            using var rsa = System.Security.Cryptography.RSA.Create(2048);
            var request = new CertificateRequest("CN=AlphaID-RADIUS-PEAP-UDP", rsa,
                System.Security.Cryptography.HashAlgorithmName.SHA256,
                System.Security.Cryptography.RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
                new System.Security.Cryptography.OidCollection { new System.Security.Cryptography.Oid("1.3.6.1.5.5.7.3.1") }, critical: false));

            var san = new SubjectAlternativeNameBuilder();
            san.AddDnsName("localhost");
            san.AddIpAddress(IPAddress.Loopback);
            request.CertificateExtensions.Add(san.Build());

            // 直接返回 CreateSelfSigned 生成的证书（私钥可导出），不走 LoadPkcs12（会变 non-exportable）。
            return request.CreateSelfSigned(
                DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        }
    }

    private sealed class StubPasswordAuthenticator : IPasswordAuthenticator
    {
        public Task<PasswordVerificationResult> VerifyAsync(string userName, string password, CancellationToken cancellationToken = default)
            => Task.FromResult(PasswordVerificationResult.Succeeded);

        public Task<string?> GetNtHashAsync(string userName, CancellationToken cancellationToken = default)
            => Task.FromResult<string?>("000102030405060708090A0B0C0D0E0F");
    }

    [Fact]
    public async Task PeapOverUdp_CompletesFullAuthentication_AndAccepts()
    {
        // 1. 端口 0：由操作系统分配空闲端口，避免多实例并行时的端口竞争。
        // 2. 构造服务端：内存 NAS 解析器 + 空认证器集合（EAP 路径不参与）+ EAP 会话管理器。
        var client = new RadiusClient("simulated-nas", "127.0.0.1", SharedSecret);
        var (scopeFactory, _) = RadiusTestServiceFactory.Build(
            client, new StubPasswordAuthenticator(), new TestCertificateProvider(),
            Array.Empty<IRadiusAuthenticator>());

        var server = new RadiusUdpServer(
            scopeFactory,
            new RadiusResponseCache(),
            Options.Create(new RadiusServerOptions()),
            NullLogger<RadiusUdpServer>.Instance)
        {
            ListenEndPoint = new IPEndPoint(IPAddress.Loopback, 0),
        };

        // 3. 启动服务器（BackgroundService.StartAsync 会执行 ExecuteAsync）。
        await server.StartAsync(CancellationToken.None);

        try
        {
            // 回读系统分配的实际端口。
            IPEndPoint serverEndPoint = server.ActualEndPoint!;

            // 4. 用真实 UDP 传输驱动模拟 NAS 完成完整 PEAP 认证。
            // 注意：TLS 握手多轮往返在双框架并行/机器负载高时可能超过默认 5 秒超时，故显式调大。
            using var transport = new UdpRadiusTransport(serverEndPoint, SharedSecret, receiveTimeout: TimeSpan.FromSeconds(30));
            using var driver = new PeapNasTlsDriver(transport)
            {
                UserName = "alice",
                // 与服务端 StubPasswordAuthenticator.GetNtHashAsync 返回的 NT-Hash 一致。
                NtHash = Enumerable.Range(0, 16).Select(i => (byte)i).ToArray(),
            };

            // PEAP：Identity → 版本协商 → TLS 握手（经 UDP 多轮往返）→ 隧道建立。
            await driver.DriveTlsEstablishmentAsync(TestContext.Current.CancellationToken);
            Assert.True(driver.IsTlsEstablished, "TLS 隧道未建立");

            // 内层 EAP-Identity 响应 → 内层 EAP-MSCHAPv2 挑战。
            byte[] innerIdentityRequest = driver.PendingInnerRequest!;
            Assert.Equal(Radius.Eap.EapMessage.TypeIdentity, innerIdentityRequest[4]);

            byte[] innerIdentityResponse = Radius.Eap.EapMessage.Build(
                Radius.Eap.EapMessage.CodeResponse, innerIdentityRequest[1],
                [Radius.Eap.EapMessage.TypeIdentity, (byte)'a', (byte)'l', (byte)'i', (byte)'c', (byte)'e']);

            byte[]? innerMsChapChallenge = await driver.SendInnerResponseAsync(innerIdentityResponse, TestContext.Current.CancellationToken);
            Assert.NotNull(innerMsChapChallenge);
            Assert.Equal(Radius.Eap.EapMessage.TypeMsChapV2, innerMsChapChallenge![4]);

            // 内层 EAP-MSCHAPv2 响应（计算 NT-Response）→ 驱动完整收尾 → Access-Accept。
            byte[] innerMsChapResponse = driver.BuildInnerMsChap2Response(innerMsChapChallenge);
            await driver.CompleteInnerMsChapV2Async(innerMsChapResponse, TestContext.Current.CancellationToken);

            Assert.NotNull(driver.LastFinalResult);
            Assert.True(driver.LastFinalResult!.Succeeded, "经真实 UDP 传输的 PEAP/MS-CHAPv2 认证应成功");
        }
        finally
        {
            await server.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task EapRequest_WithoutMessageAuthenticator_IsSilentlyDropped()
    {
        // 构造服务端。
        var client = new RadiusClient("simulated-nas", "127.0.0.1", SharedSecret);
        var (scopeFactory, _) = RadiusTestServiceFactory.Build(
            client, new StubPasswordAuthenticator(), new TestCertificateProvider(),
            Array.Empty<IRadiusAuthenticator>());

        var server = new RadiusUdpServer(
            scopeFactory,
            new RadiusResponseCache(),
            Options.Create(new RadiusServerOptions()),
            NullLogger<RadiusUdpServer>.Instance)
        {
            ListenEndPoint = new IPEndPoint(IPAddress.Loopback, 0),
        };

        await server.StartAsync(CancellationToken.None);

        try
        {
            IPEndPoint serverEndPoint = server.ActualEndPoint!;

            // 构造一个含 EAP-Message 但缺 Message-Authenticator 的 Access-Request（违反 RFC 3579 §3.3）。
            byte[] eapIdentityResponse = Radius.Eap.EapMessage.Build(
                Radius.Eap.EapMessage.CodeResponse, 0,
                [Radius.Eap.EapMessage.TypeIdentity, (byte)'a']);

            var attributes = new List<RadiusAttribute>
            {
                new(RadiusAttributeType.EapMessage, eapIdentityResponse),
                new(RadiusAttributeType.UserName, "alice"),
            };
            var request = new RadiusPacket(
                RadiusCode.AccessRequest, 1, RadiusAuthenticator.CreateRequest(), attributes);

            using var udp = new UdpClient(AddressFamily.InterNetwork);
            byte[] requestBytes = request.Encode();
            await udp.SendAsync(requestBytes, serverEndPoint, TestContext.Current.CancellationToken);

            // 服务器应静默丢弃（不响应）。在短超时内不应收到任何报文。
            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
            try
            {
                await udp.ReceiveAsync(timeoutCts.Token);
                Assert.Fail("缺少 Message-Authenticator 的 EAP 请求应被静默丢弃，不应收到响应。");
            }
            catch (OperationCanceledException)
            {
                // 预期：超时未收到响应，即服务器静默丢弃。
            }
        }
        finally
        {
            await server.StopAsync(CancellationToken.None);
        }
    }

    /// <summary>
    /// 计数认证器：记录被调用的次数，用于验证重传去重（认证不应被重复执行）。
    /// </summary>
    private sealed class CountingPapAuthenticator : IRadiusAuthenticator
    {
        private int _invocations;
        public int Invocations => _invocations;

        public bool CanHandle(RadiusAuthenticationContext context)
            => !string.IsNullOrEmpty(context.UserName) && context.Password != null;

        public Task<RadiusAuthenticationResult> AuthenticateAsync(RadiusAuthenticationContext context, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _invocations);
            return Task.FromResult(RadiusAuthenticationResult.Success());
        }
    }

    [Fact]
    public async Task PapRequest_Retransmitted_ReturnsCachedResponse_AndAuthenticatesOnce()
    {
        // 构造服务端：计数认证器用于验证「重传不重复认证」。
        var client = new RadiusClient("simulated-nas", "127.0.0.1", SharedSecret);
        var countingAuth = new CountingPapAuthenticator();
        var (scopeFactory, _) = RadiusTestServiceFactory.Build(
            client, new StubPasswordAuthenticator(), new TestCertificateProvider(),
            [countingAuth]);

        var server = new RadiusUdpServer(
            scopeFactory,
            new RadiusResponseCache(),
            Options.Create(new RadiusServerOptions()),
            NullLogger<RadiusUdpServer>.Instance)
        {
            ListenEndPoint = new IPEndPoint(IPAddress.Loopback, 0),
        };

        await server.StartAsync(CancellationToken.None);

        try
        {
            IPEndPoint serverEndPoint = server.ActualEndPoint!;

            // 构造一个 PAP Access-Request（固定 Identifier 与 Authenticator，模拟 NAS 重传同一请求）。
            byte[] requestAuthenticator = RadiusAuthenticator.CreateRequest();
            byte[] encryptedPassword = RadiusAuthenticator.EncryptPassword("password123", SharedSecret, requestAuthenticator);

            var attributes = new List<RadiusAttribute>
            {
                new(RadiusAttributeType.UserName, "alice"),
                new(RadiusAttributeType.UserPassword, encryptedPassword),
            };
            var request = new RadiusPacket(RadiusCode.AccessRequest, 7, requestAuthenticator, attributes);
            byte[] requestBytes = request.Encode();

            using var udp = new UdpClient(AddressFamily.InterNetwork);

            // 第一次发送。
            await udp.SendAsync(requestBytes, serverEndPoint, TestContext.Current.CancellationToken);
            UdpReceiveResult first = await udp.ReceiveAsync(TestContext.Current.CancellationToken);
            Assert.Equal(RadiusCode.AccessAccept, RadiusPacketParser.Parse(first.Buffer).Code);
            Assert.Equal(1, countingAuth.Invocations);

            // 重传同一请求（相同 Identifier、Authenticator、源端口）。
            await udp.SendAsync(requestBytes, serverEndPoint, TestContext.Current.CancellationToken);
            UdpReceiveResult second = await udp.ReceiveAsync(TestContext.Current.CancellationToken);
            Assert.Equal(RadiusCode.AccessAccept, RadiusPacketParser.Parse(second.Buffer).Code);

            // 关键断言：重传命中缓存，认证器不应被再次调用。
            Assert.Equal(1, countingAuth.Invocations);
        }
        finally
        {
            await server.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task PapRequest_Success_ReturnsClassAttribute_ForAccountingCorrelation()
    {
        // 认证成功时 Access-Accept 应下发 Class 属性（认证会话标识），供 NAS 在后续
        // Accounting-Request 中回传以关联计费记录（RFC 2865 §5.25）；同时应落一条认证会话记录。
        var client = new RadiusClient("simulated-nas", "127.0.0.1", SharedSecret);
        var authSessionStore = new InMemoryRadiusAuthSessionStore();
        var (scopeFactory, _) = RadiusTestServiceFactory.Build(
            client, new StubPasswordAuthenticator(), new TestCertificateProvider(),
            [new CountingPapAuthenticator()],
            authSessionStore: authSessionStore);

        var server = new RadiusUdpServer(
            scopeFactory,
            new RadiusResponseCache(),
            Options.Create(new RadiusServerOptions()),
            NullLogger<RadiusUdpServer>.Instance)
        {
            ListenEndPoint = new IPEndPoint(IPAddress.Loopback, 0),
        };

        await server.StartAsync(CancellationToken.None);

        try
        {
            IPEndPoint serverEndPoint = server.ActualEndPoint!;

            byte[] requestAuthenticator = RadiusAuthenticator.CreateRequest();
            byte[] encryptedPassword = RadiusAuthenticator.EncryptPassword("password123", SharedSecret, requestAuthenticator);

            var attributes = new List<RadiusAttribute>
            {
                new(RadiusAttributeType.UserName, "alice"),
                new(RadiusAttributeType.UserPassword, encryptedPassword),
            };
            var request = new RadiusPacket(RadiusCode.AccessRequest, 1, requestAuthenticator, attributes);

            using var udp = new UdpClient(AddressFamily.InterNetwork);
            await udp.SendAsync(request.Encode(), serverEndPoint, TestContext.Current.CancellationToken);
            UdpReceiveResult response = await udp.ReceiveAsync(TestContext.Current.CancellationToken);

            RadiusPacket parsed = RadiusPacketParser.Parse(response.Buffer);
            Assert.Equal(RadiusCode.AccessAccept, parsed.Code);

            // 断言：Access-Accept 携带 Class 属性，值为「auth-」前缀 + 32 位十六进制 GUID。
            RadiusAttribute? classAttr = parsed.GetAttribute(RadiusAttributeType.Class);
            Assert.NotNull(classAttr);
            string classValue = classAttr!.GetString();
            Assert.StartsWith("auth-", classValue);
            Assert.Equal(37, classValue.Length); // "auth-" (5) + 32 hex

            // 认证会话记录与响应中的 Class 一一对应。
            RadiusAuthSession recorded = Assert.Single(authSessionStore.Sessions);
            Assert.Equal(classValue, recorded.AuthClass);
            Assert.Equal("alice", recorded.UserName);
        }
        finally
        {
            await server.StopAsync(CancellationToken.None);
        }
    }

    [Theory]
    [InlineData(0, false)]    // 默认 0：不下发 Acct-Interim-Interval。
    [InlineData(300, true)]   // 配置 300 秒：下发且值正确编码为 4 字节大端。
    [InlineData(86400, true)] // 大值（> 65535）验证 4 字节大端编码正确性。
    public async Task PapRequest_Success_IssuesAcctInterimInterval_WhenConfigured(int intervalSeconds, bool shouldIssue)
    {
        // 认证成功时，若配置了计费更新间隔，Access-Accept 应下发 Acct-Interim-Interval（RFC 2869 §5.28）。
        var client = new RadiusClient("simulated-nas", "127.0.0.1", SharedSecret);
        var (scopeFactory, _) = RadiusTestServiceFactory.Build(
            client, new StubPasswordAuthenticator(), new TestCertificateProvider(),
            [new CountingPapAuthenticator()]);

        var options = new RadiusServerOptions { AccountingInterimIntervalSeconds = intervalSeconds };
        var server = new RadiusUdpServer(
            scopeFactory,
            new RadiusResponseCache(),
            Options.Create(options),
            NullLogger<RadiusUdpServer>.Instance)
        {
            ListenEndPoint = new IPEndPoint(IPAddress.Loopback, 0),
        };

        await server.StartAsync(CancellationToken.None);

        try
        {
            IPEndPoint serverEndPoint = server.ActualEndPoint!;

            byte[] requestAuthenticator = RadiusAuthenticator.CreateRequest();
            byte[] encryptedPassword = RadiusAuthenticator.EncryptPassword("password123", SharedSecret, requestAuthenticator);

            var attributes = new List<RadiusAttribute>
            {
                new(RadiusAttributeType.UserName, "alice"),
                new(RadiusAttributeType.UserPassword, encryptedPassword),
            };
            var request = new RadiusPacket(RadiusCode.AccessRequest, 1, requestAuthenticator, attributes);

            using var udp = new UdpClient(AddressFamily.InterNetwork);
            await udp.SendAsync(request.Encode(), serverEndPoint, TestContext.Current.CancellationToken);
            UdpReceiveResult response = await udp.ReceiveAsync(TestContext.Current.CancellationToken);

            RadiusPacket parsed = RadiusPacketParser.Parse(response.Buffer);
            Assert.Equal(RadiusCode.AccessAccept, parsed.Code);

            RadiusAttribute? intervalAttr = parsed.GetAttribute(RadiusAttributeType.AcctInterimInterval);
            if (shouldIssue)
            {
                Assert.NotNull(intervalAttr);
                byte[] value = intervalAttr!.Value;
                Assert.Equal(4, value.Length);
                // 4 字节大端解码。
                int actual = (value[0] << 24) | (value[1] << 16) | (value[2] << 8) | value[3];
                Assert.Equal(intervalSeconds, actual);
            }
            else
            {
                Assert.Null(intervalAttr);
            }
        }
        finally
        {
            await server.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task EapRequest_Retransmitted_ReturnsIdenticalResponse_AndDifferentIdentifier_DoesNotCollide()
    {
        // 构造服务端（EAP 路径）。
        var client = new RadiusClient("simulated-nas", "127.0.0.1", SharedSecret);
        var (scopeFactory, _) = RadiusTestServiceFactory.Build(
            client, new StubPasswordAuthenticator(), new TestCertificateProvider(),
            Array.Empty<IRadiusAuthenticator>());

        var server = new RadiusUdpServer(
            scopeFactory,
            new RadiusResponseCache(),
            Options.Create(new RadiusServerOptions()),
            NullLogger<RadiusUdpServer>.Instance)
        {
            ListenEndPoint = new IPEndPoint(IPAddress.Loopback, 0),
        };

        await server.StartAsync(CancellationToken.None);

        try
        {
            IPEndPoint serverEndPoint = server.ActualEndPoint!;

            // 构造 EAP 首轮请求：EAP-Response/Identity（无 State），服务端应创建新会话并下发 PEAP 版本协商。
            byte[] requestAuthenticator = RadiusAuthenticator.CreateRequest();
            byte[] identityResponse = Radius.Eap.EapMessage.Build(
                Radius.Eap.EapMessage.CodeResponse, 0,
                [Radius.Eap.EapMessage.TypeIdentity, (byte)'a', (byte)'l', (byte)'i', (byte)'c', (byte)'e']);

            byte[] BuildRequest(byte identifier)
            {
                var attrs = new List<RadiusAttribute>
                {
                    new(RadiusAttributeType.EapMessage, identityResponse),
                    new(RadiusAttributeType.UserName, "alice"),
                    new(RadiusAttributeType.MessageAuthenticator, new byte[RadiusAuthenticator.Length]),
                };
                byte[] ma = RadiusAuthenticator.ComputeMessageAuthenticator(
                    RadiusCode.AccessRequest, identifier, requestAuthenticator, attrs, SharedSecret);
                attrs[2] = new RadiusAttribute(RadiusAttributeType.MessageAuthenticator, ma);
                return new RadiusPacket(RadiusCode.AccessRequest, identifier, requestAuthenticator, attrs).Encode();
            }

            using var udp = new UdpClient(AddressFamily.InterNetwork);

            // 首轮请求（Identifier=1）。
            byte[] firstRequest = BuildRequest(1);
            await udp.SendAsync(firstRequest, serverEndPoint, TestContext.Current.CancellationToken);
            UdpReceiveResult first = await udp.ReceiveAsync(TestContext.Current.CancellationToken);
            RadiusPacket firstResponse = RadiusPacketParser.Parse(first.Buffer);
            Assert.Equal(RadiusCode.AccessChallenge, firstResponse.Code);

            // 重传完全相同的首轮请求（相同 Identifier=1、Authenticator、源端口）。
            await udp.SendAsync(firstRequest, serverEndPoint, TestContext.Current.CancellationToken);
            UdpReceiveResult retransmit = await udp.ReceiveAsync(TestContext.Current.CancellationToken);
            RadiusPacket retransmitResponse = RadiusPacketParser.Parse(retransmit.Buffer);
            Assert.Equal(RadiusCode.AccessChallenge, retransmitResponse.Code);

            // 关键断言 1：重传命中缓存，返回与首次完全一致的响应字节（含相同的 State 令牌）。
            // 若未命中而重新处理，会创建新会话并生成新随机 State，字节必然不同。
            Assert.Equal(first.Buffer, retransmit.Buffer);

            // 不同 Identifier 的新请求（Identifier=2，其余相同）应视为新轮次，不得命中首轮缓存。
            byte[] nextRequest = BuildRequest(2);
            await udp.SendAsync(nextRequest, serverEndPoint, TestContext.Current.CancellationToken);
            UdpReceiveResult differentRound = await udp.ReceiveAsync(TestContext.Current.CancellationToken);
            RadiusPacket differentResponse = RadiusPacketParser.Parse(differentRound.Buffer);
            Assert.Equal(RadiusCode.AccessChallenge, differentResponse.Code);

            // 关键断言 2：Identifier 不同 → 指纹不同 → 未命中缓存，服务端重新处理并生成新的 State 令牌。
            string firstState = Convert.ToHexString(firstResponse.GetAttribute(RadiusAttributeType.State)!.Value);
            string differentState = Convert.ToHexString(differentResponse.GetAttribute(RadiusAttributeType.State)!.Value);
            Assert.NotEqual(firstState, differentState);
        }
        finally
        {
            await server.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task PeapTlsHandshake_RetransmittedRound_ReturnsIdenticalResponse_AndHandshakeCompletes()
    {
        // 构造服务端（EAP 路径）。
        var client = new RadiusClient("simulated-nas", "127.0.0.1", SharedSecret);
        var (scopeFactory, _) = RadiusTestServiceFactory.Build(
            client, new StubPasswordAuthenticator(), new TestCertificateProvider(),
            Array.Empty<IRadiusAuthenticator>());

        var server = new RadiusUdpServer(
            scopeFactory,
            new RadiusResponseCache(),
            Options.Create(new RadiusServerOptions()),
            NullLogger<RadiusUdpServer>.Instance)
        {
            ListenEndPoint = new IPEndPoint(IPAddress.Loopback, 0),
        };

        await server.StartAsync(CancellationToken.None);

        try
        {
            IPEndPoint serverEndPoint = server.ActualEndPoint!;

            using var transport = new UdpRadiusTransport(serverEndPoint, SharedSecret, receiveTimeout: TimeSpan.FromSeconds(30));
            using var driver = new PeapNasTlsDriver(transport)
            {
                UserName = "alice",
                NtHash = Enumerable.Range(0, 16).Select(i => (byte)i).ToArray(),
            };

            // 记录在第 N 轮重传后观察到的「首次响应 vs 重传响应」一致性。
            int retransmittedRound = -1;
            bool responsesMatched = false;

            await driver.DriveTlsEstablishmentAsync(onRoundCompleted: async round =>
            {
                // 在 TLS 握手第 2 轮完成后触发一次重传（第 1 轮是 ClientHello，第 2 轮起进入真实握手数据往返）。
                if (round != 2 || retransmittedRound >= 0)
                    return;

                TransportResult? originalNullable = driver.LastRoundResult;
                Assert.True(originalNullable.HasValue, "第 2 轮握手完成后应已有响应结果。");
                TransportResult original = originalNullable!.Value;
                Assert.True(original.IsChallenge);

                TransportResult retransmit = await driver.RetransmitLastAsync(TestContext.Current.CancellationToken);

                // 关键断言：重传命中缓存，返回与首次完全一致的 EAP-Message 与 State。
                responsesMatched =
                    retransmit.IsChallenge &&
                    retransmit.EapMessage != null &&
                    original.EapMessage != null &&
                    retransmit.EapMessage.SequenceEqual(original.EapMessage) &&
                    (retransmit.State == null && original.State == null ||
                     retransmit.State != null && original.State != null && retransmit.State.SequenceEqual(original.State));

                retransmittedRound = round;
            }, TestContext.Current.CancellationToken);

            Assert.Equal(2, retransmittedRound);
            Assert.True(responsesMatched, "TLS 握手轮次重传应命中缓存并返回与首次一致的响应。");

            // 重传后握手应继续正常完成。
            Assert.True(driver.IsTlsEstablished, "重传不应破坏 TLS 握手，隧道应正常建立。");
        }
        finally
        {
            await server.StopAsync(CancellationToken.None);
        }
    }
}
