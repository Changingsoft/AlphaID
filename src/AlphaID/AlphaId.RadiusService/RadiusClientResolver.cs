using AlphaId.EntityFramework;
using AlphaId.Radius;
using Microsoft.EntityFrameworkCore;
using System.Net;

namespace AlphaId.RadiusService;

/// <summary>
/// 根据 RADIUS 报文来源 IP 解析对应的 NAS 客户端（<see cref="RadiusClient"/>）。
/// </summary>
public class RadiusClientResolver(RadiusDbContext dbContext)
{
    /// <summary>
    /// 查找与指定来源 IP 匹配的、已启用的 NAS 客户端。
    /// </summary>
    /// <param name="remoteIp">RADIUS 报文来源 IP。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>匹配的客户端；若不存在则返回 null。</returns>
    public async Task<RadiusClient?> ResolveAsync(IPAddress remoteIp, CancellationToken cancellationToken = default)
    {
        // 先加载所有启用的客户端，再在内存中按 IP/CIDR 匹配。
        // 客户端数量通常有限（几十到几百），内存匹配足够高效且逻辑清晰。
        List<RadiusClient> clients = await dbContext.RadiusClients
            .AsNoTracking()
            .Where(c => c.Enabled)
            .ToListAsync(cancellationToken);

        return clients.FirstOrDefault(c => c.Matches(remoteIp));
    }
}
