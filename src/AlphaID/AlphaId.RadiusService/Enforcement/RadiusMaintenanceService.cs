using AlphaId.EntityFramework;
using AlphaId.Radius.Accounting;
using AlphaId.Radius.Quota;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AlphaId.RadiusService.Enforcement;

/// <summary>
/// 基于 EF Core 的周期巡检实现。
/// </summary>
/// <remarks>
/// <para>
/// 1. 失效会话：在线会话的 LastSeenAt 早于「当前时间 - StaleSessionFactor × Interim 周期」时标记为 Stale
///    （NAS 崩溃或链路中断导致永远收不到 Stop）。时间比较在内存中完成，避免 SQLite 对 DateTimeOffset 翻译差异。
/// </para>
/// <para>
/// 2. 配额执行恢复：占用超时未完成（实例异常）的状态行释放占用并立即入队重试；
///    失败后 NextRetryAt 到期的状态行重新占用并入队。
/// </para>
/// </remarks>
public sealed class RadiusMaintenanceService(
    RadiusDbContext dbContext,
    IOptions<RadiusServerOptions> options,
    IRadiusEnforcementQueue queue,
    ILogger<RadiusMaintenanceService> logger) : IRadiusMaintenanceService
{
    private readonly RadiusDbContext _dbContext = dbContext;
    private readonly RadiusServerOptions _options = options.Value;
    private readonly IRadiusEnforcementQueue _queue = queue;
    private readonly ILogger<RadiusMaintenanceService> _logger = logger;

    /// <inheritdoc />
    public async Task RunOnceAsync(CancellationToken cancellationToken = default)
    {
        DateTime nowUtc = DateTime.UtcNow;
        await SweepStaleSessionsAsync(nowUtc, cancellationToken).ConfigureAwait(false);
        await RecoverEnforcementAsync(nowUtc, cancellationToken).ConfigureAwait(false);
    }

    private async Task SweepStaleSessionsAsync(DateTime nowUtc, CancellationToken cancellationToken)
    {
        int intervalSeconds = _options.AccountingInterimIntervalSeconds > 0 ? _options.AccountingInterimIntervalSeconds : 60;
        double factor = _options.StaleSessionFactor > 0 ? _options.StaleSessionFactor : 3;
        DateTimeOffset cutoff = new DateTimeOffset(nowUtc, TimeSpan.Zero).AddSeconds(-intervalSeconds * factor);

        List<OnlineSessionProbe> onlineSessions = await _dbContext.RadiusSessions
            .AsNoTracking()
            .Where(s => s.Status == RadiusSessionStatus.Online)
            .Select(s => new OnlineSessionProbe { Id = s.Id, LastSeenAt = s.LastSeenAt })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        long[] staleIds = onlineSessions.Where(s => s.LastSeenAt < cutoff).Select(s => s.Id).ToArray();
        if (staleIds.Length == 0)
            return;

        DateTimeOffset closedAt = new(nowUtc, TimeSpan.Zero);
        int affected = await _dbContext.RadiusSessions
            .Where(s => staleIds.Contains(s.Id) && s.Status == RadiusSessionStatus.Online)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, RadiusSessionStatus.Stale)
                .SetProperty(x => x.ClosedAt, closedAt)
                .SetProperty(x => x.TerminateCause, AccountingTerminateCause.LostService),
                cancellationToken)
            .ConfigureAwait(false);

        if (affected > 0)
            _logger.LogInformation("巡检：{Count} 个超时无更新的在线会话已标记为失效（Stale）。", affected);
    }

    private async Task RecoverEnforcementAsync(DateTime nowUtc, CancellationToken cancellationToken)
    {
        // 1) 回收占用超时仍未完成的状态行（实例崩溃/重启导致任务丢失）。
        DateTime claimCutoff = nowUtc.AddSeconds(-Math.Max(1, _options.EnforcementClaimTimeoutSeconds));
        List<RadiusQuotaState> claimedStates = await _dbContext.RadiusQuotaStates
            .AsNoTracking()
            .Where(s => s.EnforcementClaimed && s.LastEnforcedAt == null)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        foreach (RadiusQuotaState state in claimedStates.Where(s => s.ClaimedAt == null || s.ClaimedAt.Value <= claimCutoff))
        {
            int released = await _dbContext.RadiusQuotaStates
                .Where(s => s.Id == state.Id && s.EnforcementClaimed && s.LastEnforcedAt == null)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.EnforcementClaimed, false)
                    .SetProperty(x => x.NextRetryAt, nowUtc)
                    .SetProperty(x => x.WhenUpdated, nowUtc),
                    cancellationToken)
                .ConfigureAwait(false);

            if (released > 0)
                _logger.LogWarning("巡检：释放超时的配额执行占用（Subject={SubjectId}, Period={PeriodKey}），等待重试。",
                    state.SubjectId, state.PeriodKey);
        }

        // 2) 重试到期：重新占用并入队。
        List<RadiusQuotaState> retryCandidates = await _dbContext.RadiusQuotaStates
            .AsNoTracking()
            .Where(s => !s.EnforcementClaimed && s.LastEnforcedAt == null && s.NextRetryAt != null)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        foreach (RadiusQuotaState state in retryCandidates.Where(s => s.NextRetryAt <= nowUtc))
        {
            DateTime claimedAt = DateTime.UtcNow;
            int claimed = await _dbContext.RadiusQuotaStates
                .Where(s => s.Id == state.Id && !s.EnforcementClaimed && s.LastEnforcedAt == null)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.EnforcementClaimed, true)
                    .SetProperty(x => x.ClaimedAt, claimedAt)
                    .SetProperty(x => x.EnforcementAttempts, x => x.EnforcementAttempts + 1)
                    .SetProperty(x => x.WhenUpdated, claimedAt),
                    cancellationToken)
                .ConfigureAwait(false);

            if (claimed == 1)
                _queue.Enqueue(new RadiusEnforcementJob(state.SubjectId, state.PeriodKey));
        }
    }

    private sealed class OnlineSessionProbe
    {
        public long Id { get; set; }

        public DateTimeOffset LastSeenAt { get; set; }
    }
}
