using AlphaId.Radius;
using AlphaId.Radius.Authentication;
using AlphaId.RadiusService.Eap;
using AlphaId.RadiusService.Security;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace AlphaId.RadiusService.Tests;

/// <summary>
/// 真实 UDP 传输层 + PEAP 协议层分片重组联调测试。
/// </summary>
/// <remarks>
/// 使用一张体积超过单 RADIUS 报文承载能力的超大证书（含大量 SAN 项），
/// 使 TLS 握手的 ServerHello + 证书消息超过 3000 字节的 PEAP 分片预算，
/// 触发 RFC 2716 的 PEAP 协议层分片，验证跨多个 Access-Challenge 的分片重组能正确完成握手，
/// 最终完成完整 PEAP/MS-CHAPv2 认证并收到 Access-Accept。
/// </remarks>
public sealed class PeapFragmentationOverUdpTests
{
    private const string SharedSecret = "testing123";

    /// <summary>
    /// 提供一张体积足够大（>3KB DER）的自签名证书，以触发 PEAP 协议层分片。
    /// </summary>
    private sealed class LargeCertificateProvider : ICertificateProvider
    {
        private readonly X509Certificate2 _certificate = CreateLargeSelfSigned();

        public Task<X509Certificate2> GetServerCertificateAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(_certificate);

        private static X509Certificate2 CreateLargeSelfSigned()
        {
            using var rsa = RSA.Create(2048);
            var request = new CertificateRequest("CN=AlphaID-RADIUS-PEAP-Large", rsa,
                HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
                new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, critical: false));

            // 适量 SAN 项撑大证书体积（200 项 ≈ 8~9KB），超过 3000 字节 PEAP 分片预算，
            // 触发跨多个 Access-Challenge 的分片重组，又保持在单 TLS record（16KB）内避免 SslStream 限制。
            var san = new SubjectAlternativeNameBuilder();
            for (int i = 0; i < 200; i++)
                san.AddDnsName($"host-{i:D4}.alphaid.internal.example.com");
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

    private sealed class InMemoryClientResolver(RadiusClient client) : IRadiusClientResolver
    {
        public Task<RadiusClient?> ResolveAsync(IPAddress remoteIp, CancellationToken cancellationToken = default)
            => Task.FromResult<RadiusClient?>(client.Matches(remoteIp) ? client : null);
    }

    [Fact]
    public async Task PeapOverUdp_WithOversizedCertificate_FragmentsAndCompletes()
    {
        // 1. 空闲回环端口。
        int port = FindFreeUdpPort();
        var serverEndPoint = new IPEndPoint(IPAddress.Loopback, port);

        // 2. 构造服务端（大证书 → 触发 PEAP 分片）。
        var client = new RadiusClient("simulated-nas", "127.0.0.1", SharedSecret);
        var sessionManager = new EapSessionManager(
            new EapSessionStore(), new StubPasswordAuthenticator(), new LargeCertificateProvider());

        var server = new RadiusUdpServer(
            new InMemoryClientResolver(client),
            Array.Empty<IRadiusAuthenticator>(),
            sessionManager,
            Options.Create(new RadiusServerOptions()),
            NullLogger<RadiusUdpServer>.Instance)
        {
            ListenEndPoint = serverEndPoint,
        };

        await server.StartAsync(CancellationToken.None);

        try
        {
            using var transport = new UdpRadiusTransport(serverEndPoint, SharedSecret);
            using var driver = new PeapNasTlsDriver(transport)
            {
                UserName = "alice",
                NtHash = Enumerable.Range(0, 16).Select(i => (byte)i).ToArray(),
            };

            // 完整 PEAP 认证（TLS 握手经 UDP 多轮 + PEAP 分片重组）。
            await driver.DriveTlsEstablishmentAsync();
            Assert.True(driver.IsTlsEstablished, "超大证书链下 TLS 隧道应建立");

            // 内层 EAP-Identity → MS-CHAPv2 挑战。
            byte[] innerIdentityRequest = driver.PendingInnerRequest!;
            byte[] innerIdentityResponse = AlphaId.Radius.Eap.EapMessage.Build(
                AlphaId.Radius.Eap.EapMessage.CodeResponse, innerIdentityRequest[1],
                [AlphaId.Radius.Eap.EapMessage.TypeIdentity, (byte)'a', (byte)'l', (byte)'i', (byte)'c', (byte)'e']);

            byte[]? innerMsChapChallenge = await driver.SendInnerResponseAsync(innerIdentityResponse);
            Assert.NotNull(innerMsChapChallenge);

            // 内层 MS-CHAPv2 响应 → Access-Accept。
            byte[] innerMsChapResponse = driver.BuildInnerMsChap2Response(innerMsChapChallenge!);
            byte[]? nextInner = await driver.SendInnerResponseAsync(innerMsChapResponse);

            Assert.Null(nextInner);
            Assert.NotNull(driver.LastFinalResult);
            Assert.True(driver.LastFinalResult!.Succeeded, "超大证书链下完整 PEAP/MS-CHAPv2 认证应成功");
        }
        finally
        {
            await server.StopAsync(CancellationToken.None);
        }
    }

    private static int FindFreeUdpPort()
    {
        using var udp = new UdpClient(AddressFamily.InterNetwork);
        udp.Client.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)udp.Client.LocalEndPoint!).Port;
    }
}
