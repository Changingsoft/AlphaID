using AlphaId.EntityFramework;
using AlphaId.Radius.Accounting;
using System.Net;

namespace AlphaId.RadiusService.Accounting;

/// <summary>
/// 基于 EF Core 的 RADIUS 计费存储：把每条计费事件写入
/// <see cref="AlphaId.EntityFramework.RadiusDbContext"/> 的 <see cref="AccountingSession"/> 表。
/// </summary>
/// <remarks>
/// scoped 生命周期（依赖 scoped 的 <see cref="RadiusDbContext"/>）。
/// 每个计费报文（Start / Interim-Update / Stop / On / Off）都落一条事件记录，
/// 通过 <see cref="AccountingSession.AcctSessionId"/> 关联到同一次会话。
/// </remarks>
public sealed class EfRadiusAccountingStore(RadiusDbContext dbContext) : IRadiusAccountingStore
{
    private readonly RadiusDbContext _dbContext = dbContext;

    /// <inheritdoc />
    public async Task RecordAsync(RadiusAccountingRequest request, IPAddress nasIpAddress, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(nasIpAddress);

        cancellationToken.ThrowIfCancellationRequested();

        var session = new AccountingSession(request, nasIpAddress);
        _dbContext.AccountingSessions.Add(session);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
