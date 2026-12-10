namespace AlphaId.RadiusService.Security;

/// <summary>
/// PEAP 证书配置选项。
/// </summary>
public class PeapCertificateOptions
{
    /// <summary>
    /// 配置节名称。
    /// </summary>
    public const string SectionName = "RadiusServer:PeapCertificate";

    /// <summary>
    /// 证书来源：<c>SelfSigned</c>（开发自签）或 <c>Store</c>（证书存储库 / PFX 文件）。
    /// </summary>
    public string Source { get; set; } = "SelfSigned";

    /// <summary>
    /// 证书存储库中查找的主题名称（<see cref="Source"/> 为 Store 时使用）。
    /// Windows 下按 X509Store 查找；Linux 下若配置了 PFX 路径则从文件加载。
    /// </summary>
    public string? SubjectName { get; set; }

    /// <summary>
    /// 证书存储位置（Windows X509Store 的 StoreLocation，如 <c>CurrentUser</c> 或 <c>LocalMachine</c>）。
    /// </summary>
    public string StoreLocation { get; set; } = "LocalMachine";

    /// <summary>
    /// 证书存储名称（如 <c>My</c> / Personal）。
    /// </summary>
    public string StoreName { get; set; } = "My";

    /// <summary>
    /// PFX 文件路径（Linux 或跨平台部署时，从文件加载证书与私钥）。
    /// </summary>
    public string? PfxPath { get; set; }

    /// <summary>
    /// PFX 文件密码（若文件有密码保护）。
    /// </summary>
    public string? PfxPassword { get; set; }
}
