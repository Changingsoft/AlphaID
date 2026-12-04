using AlphaId.EntityFramework;
using AlphaId.Radius;
using AlphaId.Radius.Accounting;
using System.Net;

namespace AlphaId.RadiusService.Accounting;

/// <summary>
/// 基于 EF Core 的 RADIUS 认证日志存储：把每次认证结果写入
/// <see cref="RadiusDbContext"/> 的 <see cref="RadiusAuthLog"/> 表。
/// </summary>
/// <remarks>
/// scoped 生命周期（依赖 scoped 的 <see cref="RadiusDbContext"/>）。
/// </remarks>
public sealed class EfRadiusAuthLogStore(RadiusDbContext dbContext) : IRadiusAuthLogStore
{
    private readonly RadiusDbContext _dbContext = dbContext;

    /// <inheritdoc />
    public async Task RecordAsync(
        RadiusAuthenticationMethod authMethod,
        RadiusClient client,
        IPAddress sourceIp,
        string? userName,
        string? callingStationId,
        bool succeeded,
        string? failureReason,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(sourceIp);

        cancellationToken.ThrowIfCancellationRequested();

        var log = new RadiusAuthLog(authMethod, client, sourceIp, userName, callingStationId, succeeded, failureReason);
        _dbContext.RadiusAuthLogs.Add(log);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
