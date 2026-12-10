using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace AlphaId.RadiusService.Security;

/// <summary>
/// 开发环境使用的自签名证书提供者。
/// 首次调用时生成一个自签名的 PEAP 服务器证书，并缓存复用。
/// </summary>
public class SelfSignedCertificateProvider : ICertificateProvider
{
    private readonly Lazy<X509Certificate2> _certificate = new(CreateSelfSignedCertificate);

    public Task<X509Certificate2> GetServerCertificateAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(_certificate.Value);

    private static X509Certificate2 CreateSelfSignedCertificate()
    {
        using RSA rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=AlphaID-RADIUS-PEAP", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

        // 服务器认证 EKU。
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, critical: false));

        // 主题替代名称（SAN）。
        var sanBuilder = new SubjectAlternativeNameBuilder();
        sanBuilder.AddDnsName("localhost");
        sanBuilder.AddIpAddress(System.Net.IPAddress.Loopback);
        request.CertificateExtensions.Add(sanBuilder.Build());

        // 生成自签名证书，有效期 1 年。
        X509Certificate2 cert = request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddYears(1));

        // 直接返回 CreateSelfSigned 生成的证书：其私钥（RSACng）在生成时即标记为可导出。
        // 注意：不能走 LoadPkcs12 重新加载，那会把私钥变成 non-exportable 的 CNG 持久密钥，
        // 导致 BouncyCastle 的 DotNetUtilities.GetKeyPair 导出私钥失败（TLS 握手 internal_error）。
        // cert 持有对 rsa 私钥的引用，rsa 随 using 释放不影响证书内的私钥。
        return cert;
    }
}
