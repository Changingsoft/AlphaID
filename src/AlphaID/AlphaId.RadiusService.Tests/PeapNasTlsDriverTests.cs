using AlphaId.Radius.Authentication;
using AlphaId.RadiusService.Eap;
using AlphaId.RadiusService.Security;
using Microsoft.Extensions.Logging.Abstractions;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace AlphaId.RadiusService.Tests;

/// <summary>
/// 模拟 NAS 驱动的集成测试：用真实 SslStream 客户端驱动服务端 PEAP 完成 TLS 隧道建立，
/// 并验证内层 EAP 明文可双向收发。这是阶段 D「NAS 联调」的核心验证。
/// </summary>
public sealed class PeapNasTlsDriverTests
{
    private sealed class TestCertificateProvider : ICertificateProvider
    {
        private readonly X509Certificate2 _certificate = CreateSelfSigned();

        public Task<X509Certificate2> GetServerCertificateAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(_certificate);

        private static X509Certificate2 CreateSelfSigned()
        {
            using RSA rsa = RSA.Create(2048);
            var request = new CertificateRequest("CN=AlphaID-RADIUS-PEAP-NAS", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
                new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, critical: false));

            var san = new SubjectAlternativeNameBuilder();
            san.AddDnsName("localhost");
            request.CertificateExtensions.Add(san.Build());

            using X509Certificate2 cert = request.CreateSelfSigned(
                DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
            return X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pfx), null, X509KeyStorageFlags.Exportable);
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
    public async Task DriveTlsEstablishment_CompletesFullPeapHandshake_AndInnerIdentity()
    {
        var sessionManager = new EapSessionManager(
            new EapSessionStore(),
            new StubPasswordAuthenticator(),
            new TestCertificateProvider(),
            NullLogger<EapSessionManager>.Instance);

        using var driver = new PeapNasTlsDriver(
            new InProcessRadiusTransport(sessionManager, new AlphaId.Radius.RadiusClient("simulated-nas", "127.0.0.1", "testing123")))
        {
            UserName = "alice",
        };

        // 驱动 PEAP：Identity → 版本协商 → TLS 握手 → 隧道建立。
        await driver.DriveTlsEstablishmentAsync(TestContext.Current.CancellationToken);

        Assert.True(driver.IsTlsEstablished, "TLS 隧道未建立");

        // 握手完成后，服务端应已通过隧道下发内层 EAP-Identity 请求。
        Assert.NotNull(driver.PendingInnerRequest);
        byte[] innerIdentityRequest = driver.PendingInnerRequest!;
        Assert.Equal(AlphaId.Radius.Eap.EapMessage.CodeRequest, innerIdentityRequest[0]);
        Assert.Equal(AlphaId.Radius.Eap.EapMessage.TypeIdentity, innerIdentityRequest[4]);

        // 客户端提交内层 EAP-Identity 响应（用户名），服务端应回内层 EAP-MSCHAPv2 挑战。
        byte[] innerIdentityResponse = AlphaId.Radius.Eap.EapMessage.Build(
            AlphaId.Radius.Eap.EapMessage.CodeResponse,
            innerIdentityRequest[1],
            [AlphaId.Radius.Eap.EapMessage.TypeIdentity, (byte)'a', (byte)'l', (byte)'i', (byte)'c', (byte)'e']);

        byte[]? innerMsChapChallenge = await driver.SendInnerResponseAsync(innerIdentityResponse, TestContext.Current.CancellationToken);

        Assert.NotNull(innerMsChapChallenge);
        Assert.Equal(AlphaId.Radius.Eap.EapMessage.CodeRequest, innerMsChapChallenge![0]);
        Assert.Equal(AlphaId.Radius.Eap.EapMessage.TypeMsChapV2, innerMsChapChallenge[4]);
    }

    [Fact]
    public async Task DriveFullPeap_CompletesInnerMsChapV2_AndAccepts()
    {
        var sessionManager = new EapSessionManager(
            new EapSessionStore(),
            new StubPasswordAuthenticator(),
            new TestCertificateProvider(),
            NullLogger<EapSessionManager>.Instance);

        using var driver = new PeapNasTlsDriver(
            new InProcessRadiusTransport(sessionManager, new AlphaId.Radius.RadiusClient("simulated-nas", "127.0.0.1", "testing123")))
        {
            UserName = "alice",
            // 与服务端 StubPasswordAuthenticator.GetNtHashAsync 返回的 NT-Hash 一致。
            NtHash = Enumerable.Range(0, 16).Select(i => (byte)i).ToArray(),
        };

        // 完整 PEAP 流程直至隧道建立。
        await driver.DriveTlsEstablishmentAsync(TestContext.Current.CancellationToken);

        // 提交内层 EAP-Identity 响应，获得内层 EAP-MSCHAPv2 挑战。
        byte[] innerIdentityRequest = driver.PendingInnerRequest!;
        byte[] innerIdentityResponse = AlphaId.Radius.Eap.EapMessage.Build(
            AlphaId.Radius.Eap.EapMessage.CodeResponse,
            innerIdentityRequest[1],
            [AlphaId.Radius.Eap.EapMessage.TypeIdentity, (byte)'a', (byte)'l', (byte)'i', (byte)'c', (byte)'e']);

        byte[]? innerMsChapChallenge = await driver.SendInnerResponseAsync(innerIdentityResponse, TestContext.Current.CancellationToken);
        Assert.NotNull(innerMsChapChallenge);
        Assert.Equal(AlphaId.Radius.Eap.EapMessage.TypeMsChapV2, innerMsChapChallenge![4]);

        // 构造内层 EAP-MSCHAPv2 响应（计算 NT-Response）并提交，服务端应校验通过并最终 Accept。
        byte[] innerMsChapResponse = driver.BuildInnerMsChap2Response(innerMsChapChallenge!);
        byte[]? nextInner = await driver.SendInnerResponseAsync(innerMsChapResponse, TestContext.Current.CancellationToken);

        // 内层 MS-CHAPv2 响应提交后，服务端进入最终验证阶段，应返回 Access-Accept（认证成功）。
        Assert.Null(nextInner);
        Assert.NotNull(driver.LastFinalResult);
        Assert.True(driver.LastFinalResult!.Succeeded, "PEAP/MS-CHAPv2 内层认证应成功");
    }
}
