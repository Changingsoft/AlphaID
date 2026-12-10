using AlphaId.EntityFramework;
using AlphaId.Radius;
using Microsoft.EntityFrameworkCore;
using System.Net;

namespace AlphaId.RadiusService;

/// <summary>
/// 基于 <see cref="RadiusDbContext"/> 的 NAS 客户端解析器实现。
/// </summary>
public class RadiusClientResolver(RadiusDbContext dbContext) : IRadiusClientResolver
{
    /// <inheritdoc />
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
