using AlphaId.EntityFramework;
using AlphaId.Radius.Accounting;
using AlphaId.Radius.Quota;
using Microsoft.EntityFrameworkCore;

namespace AlphaId.RadiusService.Enforcement;

/// <summary>
/// 基于 EF Core 的配额超限执行协调器。
/// </summary>
/// <remarks>
/// 多实例安全：状态行按 (SubjectId, PeriodKey) 唯一；占用采用单条条件 <c>UPDATE ... WHERE !EnforcementClaimed
/// AND LastEnforcedAt == null</c>，只有 <c>affected == 1</c> 的实例才投递任务。
/// 重试时间在内存中比较（避免 SQLite 对 DateTime 比较的翻译差异），时间写入均为 UTC。
/// </remarks>
public sealed class EfRadiusQuotaEnforcementCoordinator(
    RadiusDbContext dbContext,
    IRadiusEnforcementQueue queue) : IRadiusQuotaEnforcementCoordinator
{
    private readonly RadiusDbContext _dbContext = dbContext;

    /// <inheritdoc />
    public async Task TryEnforceAsync(string? subjectId, string periodKey, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(subjectId))
            return;

        RadiusQuotaPolicy? policy = await _dbContext.RadiusQuotaPolicies
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.SubjectId == subjectId && p.Enabled, cancellationToken)
            .ConfigureAwait(false);
        if (policy == null)
            return;

        IQueryable<RadiusSession> sessions = _dbContext.RadiusSessions
            .AsNoTracking()
            .Where(s => s.SubjectId == subjectId && s.PeriodKey == periodKey);

        long uplink = await sessions.SumAsync(s => s.InputOctets, cancellationToken).ConfigureAwait(false);
        long downlink = await sessions.SumAsync(s => s.OutputOctets, cancellationToken).ConfigureAwait(false);
        if (!policy.IsOverLimit(uplink, downlink))
            return;

        DateTime now = DateTime.UtcNow;
        RadiusQuotaState? state = await _dbContext.RadiusQuotaStates
            .FirstOrDefaultAsync(s => s.SubjectId == subjectId && s.PeriodKey == periodKey, cancellationToken)
            .ConfigureAwait(false);

        if (state == null)
        {
            var newState = new RadiusQuotaState(subjectId, periodKey, now);
            _dbContext.RadiusQuotaStates.Add(newState);
            try
            {
                await _dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                state = newState;
            }
            catch (DbUpdateException)
            {
                // 并发创建（另一实例已建同主体同周期的状态行）：回查。
                _dbContext.Entry(newState).State = EntityState.Detached;
                state = await _dbContext.RadiusQuotaStates
                    .AsNoTracking()
                    .FirstOrDefaultAsync(s => s.SubjectId == subjectId && s.PeriodKey == periodKey, cancellationToken)
                    .ConfigureAwait(false);
                if (state == null)
                    return;
            }
        }

        // 本期已成功执行：不再重复。
        if (state.LastEnforcedAt.HasValue)
            return;

        // 重试延迟未到（失败后等待巡检重试）。
        if (state.NextRetryAt.HasValue && state.NextRetryAt.Value > now)
            return;

        // 条件更新占用执行权：并发/多实例下只有一个实例 affected == 1。
        int claimed = await _dbContext.RadiusQuotaStates
            .Where(s => s.Id == state.Id && !s.EnforcementClaimed && s.LastEnforcedAt == null)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.EnforcementClaimed, true)
                .SetProperty(x => x.ClaimedAt, now)
                .SetProperty(x => x.EnforcementAttempts, x => x.EnforcementAttempts + 1)
                .SetProperty(x => x.WhenUpdated, now),
                cancellationToken)
            .ConfigureAwait(false);

        if (claimed == 1)
            queue.Enqueue(new RadiusEnforcementJob(subjectId, periodKey));
    }
}
