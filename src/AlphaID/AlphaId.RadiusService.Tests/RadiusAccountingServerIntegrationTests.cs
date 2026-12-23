using AlphaId.Radius;
using AlphaId.Radius.Accounting;
using AlphaId.RadiusService.Accounting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace AlphaId.RadiusService.Tests;

/// <summary>
/// 真实 UDP 传输层联调测试：启动真实 <see cref="RadiusAccountingServer"/>（监听回环 UDP 端口），
/// 用真实 <see cref="UdpClient"/> 发送 Accounting-Request，验证认证器校验、计费分发与
/// Accounting-Response 回发（含重传去重）。
/// </summary>
public sealed class RadiusAccountingServerIntegrationTests
{
    private const string SharedSecret = "testing123";

    /// <summary>
    /// 构造 Accounting-Request 字节，认证器按 RFC 2866 §3 计算（整包置零 MD5）。
    /// </summary>
    private static byte[] BuildAccountingRequest(byte identifier, AccountingStatusType statusType, string sessionId, string sharedSecret)
    {
        var attributes = new List<RadiusAttribute>
        {
            new(RadiusAttributeType.AcctStatusType, [(byte)statusType]),
            new(RadiusAttributeType.AcctSessionId, sessionId),
            new(RadiusAttributeType.UserName, "alice"),
            new(RadiusAttributeType.AcctSessionTime, new byte[] { 0, 0, 0, 60 }),
        };

        byte[] authenticator = RadiusAuthenticator.ComputeAccountingRequest(identifier, attributes, sharedSecret);
        return new RadiusPacket(RadiusCode.AccountingRequest, identifier, authenticator, attributes).Encode();
    }

    [Fact]
    public async Task AccountingRequest_Start_RecordsAndResponds()
    {
        var client = new RadiusClient("simulated-nas", "127.0.0.1", SharedSecret);
        var accountingStore = new InMemoryRadiusAccountingStore();
        var (scopeFactory, _) = RadiusTestServiceFactory.Build(
            client, new StubPasswordAuthenticator(), new TestCertificateProvider(),
            Array.Empty<AlphaId.Radius.Authentication.IRadiusAuthenticator>(),
            accountingStore);

        var server = new RadiusAccountingServer(
            scopeFactory,
            new RadiusResponseCache(),
            Options.Create(new RadiusServerOptions()),
            NullLogger<RadiusAccountingServer>.Instance)
        {
            ListenEndPoint = new IPEndPoint(IPAddress.Loopback, 0),
        };

        await server.StartAsync(CancellationToken.None);

        try
        {
            IPEndPoint serverEndPoint = server.ActualEndPoint!;
            byte[] requestBytes = BuildAccountingRequest(1, AccountingStatusType.Start, "sess-001", SharedSecret);

            using var udp = new UdpClient(AddressFamily.InterNetwork);
            await udp.SendAsync(requestBytes, serverEndPoint, TestContext.Current.CancellationToken);
            UdpReceiveResult response = await udp.ReceiveAsync(TestContext.Current.CancellationToken);

            RadiusPacket parsed = RadiusPacketParser.Parse(response.Buffer);
            Assert.Equal(RadiusCode.AccountingResponse, parsed.Code);
            Assert.Equal((byte)1, parsed.Identifier);
            // Accounting-Response 认证器按 RFC 2866 §4.1 计算：
            // MD5(Code + Identifier + Length + RequestAuthenticator + Attributes + SharedSecret)，响应无属性。
            RadiusPacket requestPacket = RadiusPacketParser.Parse(requestBytes);
            byte[] expectedPayload = [0x05, 1, 0x00, 20, .. requestPacket.Authenticator, .. Encoding.UTF8.GetBytes(SharedSecret)];
            Assert.Equal(MD5.HashData(expectedPayload), parsed.Authenticator);
            Assert.NotEqual(requestPacket.Authenticator, parsed.Authenticator);

            // 计费存储应记录到一条 Start 记录。
            Assert.Single(accountingStore.Records);
            Assert.Equal(AccountingStatusType.Start, accountingStore.Records[0].Request.StatusType);
            Assert.Equal("sess-001", accountingStore.Records[0].Request.SessionId);
            Assert.Equal("alice", accountingStore.Records[0].Request.UserName);
            Assert.Equal(60u, accountingStore.Records[0].Request.SessionTime);
        }
        finally
        {
            await server.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task AccountingRequest_Retransmitted_RecordsOnce()
    {
        var client = new RadiusClient("simulated-nas", "127.0.0.1", SharedSecret);
        var accountingStore = new InMemoryRadiusAccountingStore();
        var (scopeFactory, _) = RadiusTestServiceFactory.Build(
            client, new StubPasswordAuthenticator(), new TestCertificateProvider(),
            Array.Empty<AlphaId.Radius.Authentication.IRadiusAuthenticator>(),
            accountingStore);

        var server = new RadiusAccountingServer(
            scopeFactory,
            new RadiusResponseCache(),
            Options.Create(new RadiusServerOptions()),
            NullLogger<RadiusAccountingServer>.Instance)
        {
            ListenEndPoint = new IPEndPoint(IPAddress.Loopback, 0),
        };

        await server.StartAsync(CancellationToken.None);

        try
        {
            IPEndPoint serverEndPoint = server.ActualEndPoint!;
            byte[] requestBytes = BuildAccountingRequest(1, AccountingStatusType.Start, "sess-001", SharedSecret);

            using var udp = new UdpClient(AddressFamily.InterNetwork);

            // 首次发送。
            await udp.SendAsync(requestBytes, serverEndPoint, TestContext.Current.CancellationToken);
            UdpReceiveResult first = await udp.ReceiveAsync(TestContext.Current.CancellationToken);
            Assert.Equal(RadiusCode.AccountingResponse, RadiusPacketParser.Parse(first.Buffer).Code);
            Assert.Single(accountingStore.Records);

            // 重传同一请求（相同 Identifier、Authenticator、源端口）。
            await udp.SendAsync(requestBytes, serverEndPoint, TestContext.Current.CancellationToken);
            UdpReceiveResult second = await udp.ReceiveAsync(TestContext.Current.CancellationToken);
            Assert.Equal(RadiusCode.AccountingResponse, RadiusPacketParser.Parse(second.Buffer).Code);

            // 关键断言：重传命中缓存，计费存储不应被再次调用。
            Assert.Single(accountingStore.Records);
        }
        finally
        {
            await server.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task AccountingRequest_InvalidAuthenticator_IsDropped()
    {
        var client = new RadiusClient("simulated-nas", "127.0.0.1", SharedSecret);
        var accountingStore = new InMemoryRadiusAccountingStore();
        var (scopeFactory, _) = RadiusTestServiceFactory.Build(
            client, new StubPasswordAuthenticator(), new TestCertificateProvider(),
            Array.Empty<AlphaId.Radius.Authentication.IRadiusAuthenticator>(),
            accountingStore);

        var server = new RadiusAccountingServer(
            scopeFactory,
            new RadiusResponseCache(),
            Options.Create(new RadiusServerOptions()),
            NullLogger<RadiusAccountingServer>.Instance)
        {
            ListenEndPoint = new IPEndPoint(IPAddress.Loopback, 0),
        };

        await server.StartAsync(CancellationToken.None);

        try
        {
            IPEndPoint serverEndPoint = server.ActualEndPoint!;

            // 构造认证器错误的 Accounting-Request（用错误的共享密钥计算）。
            var attributes = new List<RadiusAttribute>
            {
                new(RadiusAttributeType.AcctStatusType, [(byte)AccountingStatusType.Start]),
                new(RadiusAttributeType.AcctSessionId, "sess-001"),
            };
            byte[] wrongAuthenticator = RadiusAuthenticator.ComputeAccountingRequest(1, attributes, "wrong-secret");
            byte[] requestBytes = new RadiusPacket(
                RadiusCode.AccountingRequest, 1, wrongAuthenticator, attributes).Encode();

            using var udp = new UdpClient(AddressFamily.InterNetwork);
            await udp.SendAsync(requestBytes, serverEndPoint, TestContext.Current.CancellationToken);

            // 认证器校验失败应静默丢弃，不响应、不记账。
            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
            try
            {
                await udp.ReceiveAsync(timeoutCts.Token);
                Assert.Fail("认证器错误的 Accounting-Request 应被静默丢弃。");
            }
            catch (OperationCanceledException)
            {
                // 预期：超时未收到响应。
            }

            Assert.Empty(accountingStore.Records);
        }
        finally
        {
            await server.StopAsync(CancellationToken.None);
        }
    }

    // 以下 Stub/证书 provider 与 RadiusUdpServerIntegrationTests 一致，用于构建 scope factory。
    private sealed class StubPasswordAuthenticator : AlphaId.Radius.Authentication.IPasswordAuthenticator
    {
        public Task<AlphaId.Radius.Authentication.PasswordVerificationResult> VerifyAsync(string userName, string password, CancellationToken cancellationToken = default)
            => Task.FromResult(Radius.Authentication.PasswordVerificationResult.Succeeded);

        public Task<string?> GetNtHashAsync(string userName, CancellationToken cancellationToken = default)
            => Task.FromResult<string?>("000102030405060708090A0B0C0D0E0F");
    }

    private sealed class TestCertificateProvider : Security.ICertificateProvider
    {
        private readonly System.Security.Cryptography.X509Certificates.X509Certificate2 _certificate = CreateSelfSigned();

        public Task<System.Security.Cryptography.X509Certificates.X509Certificate2> GetServerCertificateAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(_certificate);

        private static System.Security.Cryptography.X509Certificates.X509Certificate2 CreateSelfSigned()
        {
            using var rsa = System.Security.Cryptography.RSA.Create(2048);
            var request = new System.Security.Cryptography.X509Certificates.CertificateRequest(
                "CN=AlphaID-RADIUS-ACCT", rsa,
                System.Security.Cryptography.HashAlgorithmName.SHA256,
                System.Security.Cryptography.RSASignaturePadding.Pkcs1);
            // 直接返回 CreateSelfSigned 生成的证书（私钥可导出），不走 LoadPkcs12（会变 non-exportable）。
            return request.CreateSelfSigned(
                DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        }
    }
}
