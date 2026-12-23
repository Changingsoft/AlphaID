using AlphaId.Radius.Authentication;
using AlphaId.Radius.Quota;
using System.Net;

namespace AlphaId.Radius;

/// <summary>
/// 表示一个 RADIUS 客户端（NAS，Network Access Server），例如无线接入点、交换机或 VPN 网关。
/// 每个客户端通过源 IP 地址（或网段）与共享密钥（Shared Secret）来识别和验证。
/// </summary>
public class RadiusClient
{
    /// <summary>
    /// for persistence.
    /// </summary>
    protected RadiusClient()
    {
    }

    /// <summary>
    /// 使用名称创建一个 RADIUS 客户端。
    /// </summary>
    /// <param name="name">客户端名称（用于管理界面展示）。</param>
    /// <param name="ipAddress">客户端源 IP 地址或网段（CIDR 表示法，如 <c>192.168.1.0/24</c>）。</param>
    /// <param name="sharedSecret">共享密钥。</param>
    public RadiusClient(string name, string ipAddress, string sharedSecret)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(ipAddress);
        ArgumentException.ThrowIfNullOrWhiteSpace(sharedSecret);

        Name = name;
        IpAddress = ipAddress;
        SharedSecret = sharedSecret;
        Enabled = true;
        AllowedAuthenticationMethods = DefaultAuthenticationMethods;
        WhenCreated = DateTimeOffset.UtcNow;
        // 新建即视为一次修改：否则 WhenChanged 保持 default(DateTimeOffset)，
        // 管理界面会把修改时间显示成 0001-01-01。
        WhenChanged = WhenCreated;
    }

    /// <summary>
    /// 客户端标识。
    /// </summary>
    public int Id { get; protected set; }

    /// <summary>
    /// 客户端名称。
    /// </summary>
    public string Name { get; set; } = null!;

    /// <summary>
    /// 客户端源 IP 地址或网段（CIDR 表示法）。
    /// </summary>
    public string IpAddress { get; set; } = null!;

    /// <summary>
    /// 共享密钥。RADIUS 报文认证器与密码加解密均依赖此密钥，属于敏感凭据。
    /// </summary>
    public string SharedSecret { get; set; } = null!;

    /// <summary>
    /// 是否启用。禁用后，来自该客户端的请求将被静默丢弃。
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// 允许的认证方法集合（PAP / MS-CHAPv2 / PEAP / MAB 按位组合）。
    /// </summary>
    /// <remarks>
    /// 取代此前的 <c>AllowPasswordAuthentication</c> / <c>AllowMacAuthentication</c> /
    /// <c>AllowedProtocols</c> 三个字段，作为「允许哪些认证方法」的单一事实来源。
    /// </remarks>
    public RadiusAuthenticationMethodFlags AllowedAuthenticationMethods { get; set; }

    /// <summary>
    /// 限速能力：超限动作为「限速」时决定下发何种限速属性。默认 <see cref="ThrottleMode.None"/>（无法表达，超限降级为拒绝）。
    /// </summary>
    public ThrottleMode ThrottleMode { get; set; }

    /// <summary>
    /// 「仅留认证页」能力：超限动作为「仅留认证页」时决定下发何种门户属性。默认 <see cref="PortalMode.None"/>（无法表达，超限降级为拒绝）。
    /// </summary>
    public PortalMode PortalMode { get; set; }

    /// <summary>
    /// 是否支持 RFC 5176 动态授权（Disconnect-Request / CoA-Request）。默认 false：
    /// 超限只能靠 <c>Session-Timeout</c> 让 NAS 重新认证后收敛，无法立即中断在线会话。
    /// </summary>
    public bool SupportsCoA { get; set; }

    /// <summary>动态授权（CoA / Disconnect）UDP 端口，RFC 5176 默认 3799。</summary>
    public int CoAPort { get; set; } = 3799;

    /// <summary>
    /// 动态授权（CoA / Disconnect）使用的独立共享密钥；为空时沿用 <see cref="SharedSecret"/>。
    /// </summary>
    public string? CoASharedSecret { get; set; }

    /// <summary>
    /// 新建客户端默认允许的认证方法：账号密码三件套（PAP / MS-CHAPv2 / PEAP）。
    /// </summary>
    /// <remarks>
    /// MAB 默认不开启，因为它面向无用户设备（打印机、IoT），需要显式勾选。
    /// </remarks>
    public const RadiusAuthenticationMethodFlags DefaultAuthenticationMethods =
        RadiusAuthenticationMethodFlags.Pap |
        RadiusAuthenticationMethodFlags.MsChapV2 |
        RadiusAuthenticationMethodFlags.Peap;

    /// <summary>
    /// 备注。
    /// </summary>
    public string? Remark { get; set; }

    /// <summary>
    /// 创建时间。
    /// </summary>
    public DateTimeOffset WhenCreated { get; protected set; }

    /// <summary>
    /// 最后修改时间。
    /// </summary>
    public DateTimeOffset WhenChanged { get; set; }

    /// <summary>
    /// 判断给定的 IP 地址是否命中本客户端（支持单个 IP 或 CIDR 网段）。
    /// </summary>
    /// <param name="remoteIp">RADIUS 报文来源 IP。</param>
    public bool Matches(IPAddress remoteIp)
    {
        // 先尝试按网段解析。
        if (IpAddress.Contains('/'))
        {
            string[] parts = IpAddress.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 &&
                IPAddress.TryParse(parts[0], out IPAddress? network) &&
                int.TryParse(parts[1], out int prefixLength) &&
                prefixLength >= 0 && prefixLength <= (network.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128))
            {
                // 将 remoteIp 与网段比较。
                byte[] remote = remoteIp.GetAddressBytes();
                byte[] net = network.GetAddressBytes();
                int fullBytes = prefixLength / 8;
                int remBits = prefixLength % 8;

                if (remote.Length != net.Length)
                    return false;

                for (int i = 0; i < fullBytes; i++)
                    if (remote[i] != net[i])
                        return false;

                if (remBits > 0)
                {
                    int mask = (0xFF << (8 - remBits)) & 0xFF;
                    if ((remote[fullBytes] & mask) != (net[fullBytes] & mask))
                        return false;
                }

                return true;
            }
        }

        // 按单个 IP 精确匹配。
        return IPAddress.TryParse(IpAddress, out IPAddress? exact) && exact.Equals(remoteIp);
    }
}
