using System.Security.Cryptography.X509Certificates;

namespace AlphaId.RadiusService.Security;

/// <summary>
/// 提供 PEAP 认证所需的 TLS 服务器证书。
/// </summary>
/// <remarks>
/// 抽象证书的加载方式，使开发环境（自签名）与生产环境（证书存储库）能够无缝切换，
/// 并兼顾 Windows（X509Store）与 Linux（PFX 文件）的部署差异。
/// </remarks>
public interface ICertificateProvider
{
    /// <summary>
    /// 获取 PEAP 使用的服务器证书。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>TLS 服务器证书。</returns>
    Task<X509Certificate2> GetServerCertificateAsync(CancellationToken cancellationToken = default);
}
