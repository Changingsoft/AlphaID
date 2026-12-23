using AlphaId.EntityFramework;
using AlphaId.Radius;
using AlphaId.Radius.Accounting;
using AlphaId.Radius.CoA;
using AlphaId.Radius.Quota;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using System.Net;

namespace AlphaId.RadiusService.Enforcement;

/// <summary>
/// 基于 EF Core 的配额执行处理器。
/// </summary>
/// <remarks>
/// <para>
/// 对超限主体本期的在线会话按策略动作与 NAS 能力执行：
/// 动作为限速且客户端支持 CoA 且能表达限速属性 → 发送 CoA-Request（Filter-Id）；
/// 动作为拒绝 / 仅留认证页（或限速无法表达）且客户端支持 CoA → 发送 Disconnect-Request；
/// 客户端不支持 CoA → 跳过（依赖 Access-Accept 的 Session-Timeout 重认证后收敛）。
/// </para>
/// <para>
/// 每个被发起的请求都写一条 <see cref="RadiusEnforcementLog"/>；全部成功则把
/// <see cref="RadiusQuotaState"/> 标记为已完成，任一失败则释放占用并设置重试时间。
/// </para>
/// </remarks>
public sealed class EfRadiusEnforcementProcessor(
    RadiusDbContext dbContext,
    IRadiusDynamicAuthorizationSender sender,
    IOptions<RadiusServerOptions> options,
    ILogger<EfRadiusEnforcementProcessor> logger) : IRadiusEnforcementProcessor
{
    private readonly RadiusDbContext _dbContext = dbContext;
    private readonly IRadiusDynamicAuthorizationSender _sender = sender;
    private readonly RadiusServerOptions _options = options.Value;
    private readonly ILogger<EfRadiusEnforcementProcessor> _logger = logger;

    /// <inheritdoc />
    public async Task ProcessAsync(RadiusEnforcementJob job, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);

        RadiusQuotaState? state = await _dbContext.RadiusQuotaStates
            .FirstOrDefaultAsync(s => s.SubjectId == job.SubjectId && s.PeriodKey == job.PeriodKey, cancellationToken)
            .ConfigureAwait(false);
        if (state == null)
            return;

        RadiusQuotaPolicy? policy = await _dbContext.RadiusQuotaPolicies
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.SubjectId == job.SubjectId && p.Enabled, cancellationToken)
            .ConfigureAwait(false);
        if (policy == null)
        {
            // 排队期间策略被删除/停用：释放占用，不标记成功。
            await ReleaseClaimAsync(state.Id, DateTime.UtcNow, cancellationToken).ConfigureAwait(false);
            return;
        }

        // 仍然超限才执行（排队期间策略配额可能被调大）。
        IQueryable<RadiusSession> sessionQuery = _dbContext.RadiusSessions
            .AsNoTracking()
            .Where(s => s.SubjectId == job.SubjectId && s.PeriodKey == job.PeriodKey);
        long uplink = await sessionQuery.SumAsync(s => s.InputOctets, cancellationToken).ConfigureAwait(false);
        long downlink = await sessionQuery.SumAsync(s => s.OutputOctets, cancellationToken).ConfigureAwait(false);
        if (!policy.IsOverLimit(uplink, downlink))
        {
            await ReleaseClaimAsync(state.Id, DateTime.UtcNow, cancellationToken).ConfigureAwait(false);
            return;
        }

        List<RadiusSession> onlineSessions = await _dbContext.RadiusSessions
            .AsNoTracking()
            .Where(s => s.SubjectId == job.SubjectId && s.PeriodKey == job.PeriodKey && s.Status == RadiusSessionStatus.Online)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        Dictionary<int, RadiusClient> clients = await _dbContext.RadiusClients
            .AsNoTracking()
            .ToDictionaryAsync(c => c.Id, cancellationToken)
            .ConfigureAwait(false);

        bool anyFailure = false;
        string? lastError = null;

        foreach (RadiusSession session in onlineSessions)
        {
            if (!clients.TryGetValue(session.ClientId, out RadiusClient? client) || !client.SupportsCoA)
                continue; // NAS 不支持 CoA：等待 Session-Timeout 重认证后由认证策略收敛。

            IPAddress? nasAddress = session.NasIpAddress ?? ResolveClientAddress(client);
            if (nasAddress == null)
                continue;

            RadiusEnforcementKind kind = ResolveKind(policy, client, out IReadOnlyList<RadiusAttribute>? coaAttributes);

            RadiusCoAResult result = kind == RadiusEnforcementKind.CoaUpdate && coaAttributes != null
                ? await _sender.SendCoaAsync(client, nasAddress, session.UserName, session.AcctSessionId, session.FramedIpAddress, coaAttributes, cancellationToken).ConfigureAwait(false)
                : await _sender.SendDisconnectAsync(client, nasAddress, session.UserName, session.AcctSessionId, session.FramedIpAddress, cancellationToken).ConfigureAwait(false);

            DateTime nowUtc = DateTime.UtcNow;
            if (result.Succeeded)
            {
                _logger.LogInformation("主体 {SubjectId} 会话 {SessionId} 已执行 {Kind}（NAS={Client}）。",
                    job.SubjectId, session.AcctSessionId, kind, client.Name);

                if (kind == RadiusEnforcementKind.Disconnect)
                    await CloseSessionAsync(session.Id, nowUtc, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                anyFailure = true;
                lastError = result.FailureReason;
                _logger.LogWarning("主体 {SubjectId} 会话 {SessionId} 执行 {Kind} 失败：{Reason}",
                    job.SubjectId, session.AcctSessionId, kind, result.FailureReason);
            }

            _dbContext.RadiusEnforcementLogs.Add(new RadiusEnforcementLog(
                job.SubjectId,
                job.PeriodKey,
                session.Id,
                session.AcctSessionId,
                session.ClientId,
                nasAddress,
                session.UserName,
                kind,
                result.Succeeded,
                result.ResponseCode.HasValue ? (int)result.ResponseCode.Value : null,
                result.ErrorCause,
                result.FailureReason,
                nowUtc));
            await _dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        if (anyFailure)
        {
            DateTime retryAt = DateTime.UtcNow.AddSeconds(Math.Max(1, _options.EnforcementRetryDelaySeconds));
            string error = Truncate(lastError, 256) ?? "执行失败。";
            await _dbContext.RadiusQuotaStates
                .Where(s => s.Id == state.Id)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.EnforcementClaimed, false)
                    .SetProperty(x => x.NextRetryAt, retryAt)
                    .SetProperty(x => x.LastError, error)
                    .SetProperty(x => x.WhenUpdated, retryAt),
                    cancellationToken)
                .ConfigureAwait(false);
        }
        else
        {
            DateTime done = DateTime.UtcNow;
            await _dbContext.RadiusQuotaStates
                .Where(s => s.Id == state.Id)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.EnforcementClaimed, true)
                    .SetProperty(x => x.LastEnforcedAt, done)
                    .SetProperty(x => x.NextRetryAt, (DateTime?)null)
                    .SetProperty(x => x.LastError, (string?)null)
                    .SetProperty(x => x.WhenUpdated, done),
                    cancellationToken)
                .ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task<RadiusCoAResult> DisconnectSessionAsync(long radiusSessionId, CancellationToken cancellationToken = default)
    {
        RadiusSession? session = await _dbContext.RadiusSessions
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == radiusSessionId, cancellationToken)
            .ConfigureAwait(false);
        if (session == null)
            return RadiusCoAResult.Failure("会话不存在。");

        if (session.Status != RadiusSessionStatus.Online)
            return RadiusCoAResult.Failure("会话已不在线。");

        RadiusClient? client = await _dbContext.RadiusClients
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == session.ClientId, cancellationToken)
            .ConfigureAwait(false);
        if (client == null)
            return RadiusCoAResult.Failure("会话对应的 NAS 客户端不存在。");

        if (!client.SupportsCoA)
            return RadiusCoAResult.Failure("该 NAS 客户端未启用 CoA 支持，无法主动断开。");

        IPAddress? nasAddress = session.NasIpAddress ?? ResolveClientAddress(client);
        if (nasAddress == null)
            return RadiusCoAResult.Failure("无法确定 NAS 地址。");

        RadiusCoAResult result = await _sender.SendDisconnectAsync(
            client, nasAddress, session.UserName, session.AcctSessionId, session.FramedIpAddress, cancellationToken).ConfigureAwait(false);

        DateTime nowUtc = DateTime.UtcNow;
        if (result.Succeeded)
            await CloseSessionAsync(session.Id, nowUtc, cancellationToken).ConfigureAwait(false);

        _dbContext.RadiusEnforcementLogs.Add(new RadiusEnforcementLog(
            session.SubjectId,
            session.PeriodKey,
            session.Id,
            session.AcctSessionId,
            session.ClientId,
            nasAddress,
            session.UserName,
            RadiusEnforcementKind.ManualDisconnect,
            result.Succeeded,
            result.ResponseCode.HasValue ? (int)result.ResponseCode.Value : null,
            result.ErrorCause,
            result.FailureReason,
            nowUtc));
        await _dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return result;
    }

    /// <summary>
    /// 解析对一个会话应执行的动态授权动作：限速（且能表达属性）→ CoA-Request，否则 Disconnect-Request。
    /// </summary>
    private static RadiusEnforcementKind ResolveKind(RadiusQuotaPolicy policy, RadiusClient client, out IReadOnlyList<RadiusAttribute>? coaAttributes)
    {
        coaAttributes = null;
        if (policy.Action == QuotaAction.Throttle)
        {
            IReadOnlyList<RadiusAttribute>? throttle = RadiusQuotaAttributeBuilder.BuildThrottleAttributes(client, policy);
            if (throttle != null)
            {
                coaAttributes = throttle;
                return RadiusEnforcementKind.CoaUpdate;
            }

            // 限速无法在 NAS 上表达 → 与认证时一致，视同拒绝。
            return RadiusEnforcementKind.Disconnect;
        }

        return RadiusEnforcementKind.Disconnect;
    }

    private static IPAddress? ResolveClientAddress(RadiusClient client)
        => IPAddress.TryParse(client.IpAddress, out IPAddress? address) ? address : null;

    private Task CloseSessionAsync(long sessionId, DateTime nowUtc, CancellationToken cancellationToken)
    {
        DateTimeOffset closedAt = new(nowUtc, TimeSpan.Zero);
        return _dbContext.RadiusSessions
            .Where(s => s.Id == sessionId && s.Status == RadiusSessionStatus.Online)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, RadiusSessionStatus.Closed)
                .SetProperty(x => x.ClosedAt, closedAt)
                .SetProperty(x => x.TerminateCause, AccountingTerminateCause.AdminReset),
                cancellationToken);
    }

    private Task ReleaseClaimAsync(long stateId, DateTime nowUtc, CancellationToken cancellationToken)
        => _dbContext.RadiusQuotaStates
            .Where(s => s.Id == stateId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.EnforcementClaimed, false)
                .SetProperty(x => x.ClaimedAt, (DateTime?)null)
                .SetProperty(x => x.WhenUpdated, nowUtc),
                cancellationToken);

    private static string? Truncate(string? value, int maxLength)
        => value == null || value.Length <= maxLength ? value : value[..maxLength];
}
