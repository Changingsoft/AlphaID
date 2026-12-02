using AlphaId.Radius;
using AlphaId.Radius.Authentication;
using AlphaId.RadiusService.Eap;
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

            using var cert = request.CreateSelfSigned(
                DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
            return X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pfx), null);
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
            using var transport = new UdpRadiusTransport(serverEndPoint, SharedSecret);
            using var driver = new PeapNasTlsDriver(transport)
            {
                UserName = "alice",
                // 与服务端 StubPasswordAuthenticator.GetNtHashAsync 返回的 NT-Hash 一致。
                NtHash = Enumerable.Range(0, 16).Select(i => (byte)i).ToArray(),
            };

            // PEAP：Identity → 版本协商 → TLS 握手（经 UDP 多轮往返）→ 隧道建立。
            await driver.DriveTlsEstablishmentAsync();
            Assert.True(driver.IsTlsEstablished, "TLS 隧道未建立");

            // 内层 EAP-Identity 响应 → 内层 EAP-MSCHAPv2 挑战。
            byte[] innerIdentityRequest = driver.PendingInnerRequest!;
            Assert.Equal(AlphaId.Radius.Eap.EapMessage.TypeIdentity, innerIdentityRequest[4]);

            byte[] innerIdentityResponse = AlphaId.Radius.Eap.EapMessage.Build(
                AlphaId.Radius.Eap.EapMessage.CodeResponse, innerIdentityRequest[1],
                [AlphaId.Radius.Eap.EapMessage.TypeIdentity, (byte)'a', (byte)'l', (byte)'i', (byte)'c', (byte)'e']);

            byte[]? innerMsChapChallenge = await driver.SendInnerResponseAsync(innerIdentityResponse);
            Assert.NotNull(innerMsChapChallenge);
            Assert.Equal(AlphaId.Radius.Eap.EapMessage.TypeMsChapV2, innerMsChapChallenge![4]);

            // 内层 EAP-MSCHAPv2 响应（计算 NT-Response）→ 服务端校验 → Access-Accept。
            byte[] innerMsChapResponse = driver.BuildInnerMsChap2Response(innerMsChapChallenge);
            byte[]? nextInner = await driver.SendInnerResponseAsync(innerMsChapResponse);

            Assert.Null(nextInner);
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
            byte[] eapIdentityResponse = AlphaId.Radius.Eap.EapMessage.Build(
                AlphaId.Radius.Eap.EapMessage.CodeResponse, 0,
                [AlphaId.Radius.Eap.EapMessage.TypeIdentity, (byte)'a']);

            var attributes = new List<RadiusAttribute>
            {
                new(RadiusAttributeType.EapMessage, eapIdentityResponse),
                new(RadiusAttributeType.UserName, "alice"),
            };
            var request = new RadiusPacket(
                RadiusCode.AccessRequest, 1, RadiusAuthenticator.CreateRequest(), attributes);

            using var udp = new UdpClient(AddressFamily.InterNetwork);
            byte[] requestBytes = request.Encode();
            await udp.SendAsync(requestBytes, serverEndPoint);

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
            await udp.SendAsync(requestBytes, serverEndPoint);
            UdpReceiveResult first = await udp.ReceiveAsync();
            Assert.Equal(RadiusCode.AccessAccept, RadiusPacketParser.Parse(first.Buffer).Code);
            Assert.Equal(1, countingAuth.Invocations);

            // 重传同一请求（相同 Identifier、Authenticator、源端口）。
            await udp.SendAsync(requestBytes, serverEndPoint);
            UdpReceiveResult second = await udp.ReceiveAsync();
            Assert.Equal(RadiusCode.AccessAccept, RadiusPacketParser.Parse(second.Buffer).Code);

            // 关键断言：重传命中缓存，认证器不应被再次调用。
            Assert.Equal(1, countingAuth.Invocations);
        }
        finally
        {
            await server.StopAsync(CancellationToken.None);
        }
    }
}
