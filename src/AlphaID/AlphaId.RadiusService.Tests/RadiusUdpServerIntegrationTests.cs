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

    /// <summary>
    /// 内存 NAS 客户端解析器：仅识别回环地址，返回固定共享密钥的客户端。
    /// </summary>
    private sealed class InMemoryClientResolver(RadiusClient client) : IRadiusClientResolver
    {
        public Task<RadiusClient?> ResolveAsync(IPAddress remoteIp, CancellationToken cancellationToken = default)
            => Task.FromResult<RadiusClient?>(client.Matches(remoteIp) ? client : null);
    }

    [Fact]
    public async Task PeapOverUdp_CompletesFullAuthentication_AndAccepts()
    {
        // 1. 找一个空闲回环端口。
        int port = FindFreeUdpPort();
        var serverEndPoint = new IPEndPoint(IPAddress.Loopback, port);

        // 2. 构造服务端：内存 NAS 解析器 + 空认证器集合（EAP 路径不参与）+ EAP 会话管理器。
        var client = new RadiusClient("simulated-nas", "127.0.0.1", SharedSecret);
        var sessionManager = new EapSessionManager(
            new EapSessionStore(), new StubPasswordAuthenticator(), new TestCertificateProvider());

        var server = new RadiusUdpServer(
            new InMemoryClientResolver(client),
            Array.Empty<IRadiusAuthenticator>(),
            sessionManager,
            Options.Create(new RadiusServerOptions()),
            NullLogger<RadiusUdpServer>.Instance)
        {
            ListenEndPoint = serverEndPoint,
        };

        // 3. 启动服务器（BackgroundService.StartAsync 会执行 ExecuteAsync）。
        await server.StartAsync(CancellationToken.None);

        try
        {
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

    /// <summary>
    /// 绑定端口 0 获取一个由系统分配的空闲回环 UDP 端口，随后释放，返回该端口号。
    /// </summary>
    /// <remarks>
    /// 释放后端口可能被其他进程占用，属极小概率；对测试场景足够可靠。
    /// </remarks>
    private static int FindFreeUdpPort()
    {
        using var udp = new UdpClient(AddressFamily.InterNetwork);
        udp.Client.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)udp.Client.LocalEndPoint!).Port;
    }
}
