using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using System.Security.Cryptography.X509Certificates;

namespace AlphaId.RadiusService.Security;

/// <summary>
/// 生产环境使用的证书提供者，从证书存储库（Windows X509Store）或 PFX 文件（Linux / 跨平台）加载。
/// </summary>
public class StoreCertificateProvider(IOptions<PeapCertificateOptions> options, IHostEnvironment environment) : ICertificateProvider
{
    private readonly PeapCertificateOptions _options = options.Value;
    private readonly IHostEnvironment _environment = environment;

    public Task<X509Certificate2> GetServerCertificateAsync(CancellationToken cancellationToken = default)
    {
        // 优先从 PFX 文件加载（适用于 Linux 或无证书库的环境）。
        if (!string.IsNullOrWhiteSpace(_options.PfxPath))
        {
            return Task.FromResult(LoadFromPfx(ResolvePfxPath(_options.PfxPath), _options.PfxPassword));
        }

        // 从 X509Store 加载（Windows 证书存储库）。
        return Task.FromResult(LoadFromStore());
    }

    /// <summary>
    /// 把 PFX 路径解析为绝对路径：相对路径以内容根目录（ContentRoot）为基准，
    /// 便于配置里写 <c>certificates/xxx.pfx</c> 这类与运行目录解耦的路径。
    /// </summary>
    private string ResolvePfxPath(string pfxPath)
        => Path.IsPathRooted(pfxPath) ? pfxPath : Path.Combine(_environment.ContentRootPath, pfxPath);

    private static X509Certificate2 LoadFromPfx(string pfxPath, string? password)
    {
        if (!File.Exists(pfxPath))
            throw new FileNotFoundException($"未找到 PFX 证书文件：{pfxPath}", pfxPath);

        return X509CertificateLoader.LoadPkcs12FromFile(pfxPath, password, X509KeyStorageFlags.Exportable);
    }

    private X509Certificate2 LoadFromStore()
    {
        if (!Enum.TryParse(_options.StoreLocation, true, out StoreLocation location))
            throw new InvalidOperationException($"无效的证书存储位置：{_options.StoreLocation}");

        if (!Enum.TryParse(_options.StoreName, true, out StoreName name))
            throw new InvalidOperationException($"无效的证书存储名称：{_options.StoreName}");

        using var store = new X509Store(name, location);
        store.Open(OpenFlags.ReadOnly);

        // 优先按主题名查找，否则取第一个带私钥的服务器证书。
        var certificates = store.Certificates
            .Find(X509FindType.FindByTimeValid, DateTime.UtcNow, validOnly: true)
            .OfType<X509Certificate2>()
            .Where(c => c.HasPrivateKey)
            .ToList();

        X509Certificate2? match = null;
        if (!string.IsNullOrWhiteSpace(_options.SubjectName))
        {
            match = certificates.FirstOrDefault(c =>
                c.Subject.Contains(_options.SubjectName, StringComparison.OrdinalIgnoreCase));
        }

        match ??= certificates.FirstOrDefault()
            ?? throw new InvalidOperationException("证书存储库中未找到有效的服务器证书。");

        // 返回带私钥的副本（store 关闭后仍可用）。
        return X509CertificateLoader.LoadPkcs12(match.Export(X509ContentType.Pfx), null, X509KeyStorageFlags.Exportable);
    }
}
