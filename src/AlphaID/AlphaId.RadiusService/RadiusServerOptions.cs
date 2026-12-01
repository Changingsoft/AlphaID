namespace AlphaId.RadiusService;

/// <summary>
/// RADIUS 服务配置选项。
/// </summary>
public class RadiusServerOptions
{
    /// <summary>
    /// 配置节名称。
    /// </summary>
    public const string SectionName = "RadiusServer";

    /// <summary>
    /// 认证监听地址（默认 0.0.0.0）。
    /// </summary>
    public string ListenAddress { get; set; } = "0.0.0.0";

    /// <summary>
    /// 认证监听端口（RADIUS 标准认证端口为 1812）。
    /// </summary>
    public int AuthenticationPort { get; set; } = 1812;

    /// <summary>
    /// 计费监听端口（RADIUS 标准计费端口为 1813）。当前版本暂不启用计费，保留配置以便后续扩展。
    /// </summary>
    public int AccountingPort { get; set; } = 1813;

    /// <summary>
    /// 接收缓冲区大小（字节）。
    /// </summary>
    public int ReceiveBufferSize { get; set; } = 4096;
}
