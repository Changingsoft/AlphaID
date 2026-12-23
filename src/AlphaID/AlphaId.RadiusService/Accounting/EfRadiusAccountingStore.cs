using AlphaId.EntityFramework;
using AlphaId.Radius;
using AlphaId.Radius.Accounting;
using AlphaId.Radius.Authentication;
using AlphaId.RadiusService.Enforcement;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using System.Net;

namespace AlphaId.RadiusService.Accounting;

/// <summary>
/// 基于 EF Core 的 RADIUS 计费存储：每条计费事件写入
/// <see cref="AlphaId.EntityFramework.RadiusDbContext"/> 的 <see cref="AccountingSession"/> 事件表，
/// 同时把它归并到 <see cref="RadiusSession"/> 会话聚合（在线状态、累计用量、归属主体）。
/// </summary>
/// <remarks>
/// <para>
/// scoped 生命周期（依赖 scoped 的 <see cref="RadiusDbContext"/>）。
/// </para>
/// <para>
/// 多实例安全：计费计数（Octets / Packets / SessionTime）是「会话开始以来的累计值」，
/// 会话更新只允许单调递增（<c>CASE WHEN 新值 &gt; 旧值 THEN 新值 ELSE 旧值</c>），
/// 通过单条原子 <c>UPDATE</c> 完成，不丢更新、乱序/重传/跨实例重发都不会重复计量。
/// 同一会话的并发建行由「唯一过滤索引（在线行唯一）+ 冲突后重试更新」收敛；
/// 整个处理放在一个事务内。
/// </para>
/// </remarks>
public sealed class EfRadiusAccountingStore(
    RadiusDbContext dbContext,
    IOptions<RadiusServerOptions> options,
    IRadiusQuotaEnforcementCoordinator? enforcementCoordinator = null) : IRadiusAccountingStore
{
    private readonly RadiusDbContext _dbContext = dbContext;
    private readonly TimeZoneInfo _timeZone = BillingPeriod.ResolveTimeZone(options.Value.BillingTimeZoneId);
    private readonly IRadiusQuotaEnforcementCoordinator? _enforcementCoordinator = enforcementCoordinator;

    /// <inheritdoc />
    public async Task RecordAsync(
        RadiusAccountingRequest request,
        RadiusClient client,
        IPAddress nasIpAddress,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(nasIpAddress);
        cancellationToken.ThrowIfCancellationRequested();

        DateTimeOffset now = DateTimeOffset.UtcNow;
        string periodKey = BillingPeriod.GetPeriodKey(now, _timeZone);

        // 缺少 Acct-Session-Id 的报文无法归并会话，只记录事件（不阻断响应）。
        if (string.IsNullOrWhiteSpace(request.SessionId))
        {
            _dbContext.AccountingSessions.Add(new AccountingSession(request, nasIpAddress, client.Id, radiusSessionId: null));
            await _dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        string? subjectId = await ResolveSubjectIdAsync(request, cancellationToken).ConfigureAwait(false);

        await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        long? sessionId = request.StatusType switch
        {
            AccountingStatusType.Start => await HandleStartAsync(client.Id, request, nasIpAddress, subjectId, now, periodKey, cancellationToken).ConfigureAwait(false),
            AccountingStatusType.InterimUpdate => await HandleInterimUpdateAsync(client.Id, request, nasIpAddress, subjectId, now, periodKey, cancellationToken).ConfigureAwait(false),
            AccountingStatusType.Stop => await HandleStopAsync(client.Id, request, nasIpAddress, subjectId, now, periodKey, cancellationToken).ConfigureAwait(false),
            AccountingStatusType.AccountingOn => await CloseOnlineSessionsAsync(client.Id, AccountingTerminateCause.NasReboot, now, cancellationToken).ConfigureAwait(false),
            AccountingStatusType.AccountingOff => await CloseOnlineSessionsAsync(client.Id, AccountingTerminateCause.NasRequest, now, cancellationToken).ConfigureAwait(false),
            _ => null,
        };

        _dbContext.AccountingSessions.Add(new AccountingSession(request, nasIpAddress, client.Id, sessionId));
        await _dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

        // 会话用量更新后尝试触发配额超限执行（断开 / 限速）：抢占到执行权的实例投递后台任务。
        if (_enforcementCoordinator != null
            && request.StatusType is AccountingStatusType.Start or AccountingStatusType.InterimUpdate or AccountingStatusType.Stop)
        {
            await _enforcementCoordinator.TryEnforceAsync(subjectId, periodKey, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 解析计费记录的归属主体：优先按 Class 查认证会话；否则按主叫站 MAC 查设备归属人。
    /// </summary>
    private async Task<string?> ResolveSubjectIdAsync(RadiusAccountingRequest request, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(request.SessionClass))
        {
            string? subjectId = await _dbContext.RadiusAuthSessions
                .AsNoTracking()
                .Where(a => a.AuthClass == request.SessionClass)
                .Select(a => a.SubjectId)
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(subjectId))
                return subjectId;
        }

        if (MacAuthenticator.TryNormalizeMac(request.CallingStationId, out string mac))
        {
            string? subjectId = await _dbContext.RadiusDevices
                .AsNoTracking()
                .Where(d => d.MacAddress == mac)
                .Select(d => d.SubjectId)
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(subjectId))
                return subjectId;
        }

        return null;
    }

    /// <summary>Start：已有在线行则单调更新；否则新建在线行（已结束的同名会话视为历史，另起一行）。</summary>
    private async Task<long?> HandleStartAsync(
        int clientId,
        RadiusAccountingRequest request,
        IPAddress nasIpAddress,
        string? subjectId,
        DateTimeOffset now,
        string periodKey,
        CancellationToken cancellationToken)
    {
        int affected = await ApplyOnlineUpdateAsync(clientId, request, subjectId, now, close: false, cancellationToken).ConfigureAwait(false);
        if (affected > 0)
            return await FindSessionIdAsync(clientId, request.SessionId!, cancellationToken).ConfigureAwait(false);

        var session = new RadiusSession(clientId, request, nasIpAddress, subjectId, now, periodKey);
        (long? insertedId, DbUpdateException? insertError) = await TryInsertSessionAsync(session, cancellationToken).ConfigureAwait(false);
        if (insertedId.HasValue)
            return insertedId;

        // 并发插入冲突（另一实例已建在线行）：重试更新。
        affected = await ApplyOnlineUpdateAsync(clientId, request, subjectId, now, close: false, cancellationToken).ConfigureAwait(false);
        if (affected == 0 && insertError != null)
            throw insertError;

        return await FindSessionIdAsync(clientId, request.SessionId!, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Interim-Update：更新在线行；Start 丢失时补建在线行；会话已结束则只关联事件、不改状态。</summary>
    private async Task<long?> HandleInterimUpdateAsync(
        int clientId,
        RadiusAccountingRequest request,
        IPAddress nasIpAddress,
        string? subjectId,
        DateTimeOffset now,
        string periodKey,
        CancellationToken cancellationToken)
    {
        int affected = await ApplyOnlineUpdateAsync(clientId, request, subjectId, now, close: false, cancellationToken).ConfigureAwait(false);
        if (affected > 0)
            return await FindSessionIdAsync(clientId, request.SessionId!, cancellationToken).ConfigureAwait(false);

        if (!await SessionExistsAsync(clientId, request.SessionId!, cancellationToken).ConfigureAwait(false))
        {
            DateTimeOffset? startedAt = request.SessionTime is > 0
                ? now.AddSeconds(-(long)request.SessionTime.Value)
                : null;
            string effectivePeriodKey = startedAt.HasValue
                ? BillingPeriod.GetPeriodKey(startedAt.Value, _timeZone)
                : periodKey;

            var session = new RadiusSession(clientId, request, nasIpAddress, subjectId, now, effectivePeriodKey, startedAt);
            (long? insertedId, DbUpdateException? insertError) = await TryInsertSessionAsync(session, cancellationToken).ConfigureAwait(false);
            if (insertedId.HasValue)
                return insertedId;

            affected = await ApplyOnlineUpdateAsync(clientId, request, subjectId, now, close: false, cancellationToken).ConfigureAwait(false);
            if (affected == 0 && insertError != null)
                throw insertError;
        }

        // 迟到或重传的 Interim（会话已结束/失效）：不动状态，仅返回已有会话标识。
        return await FindSessionIdAsync(clientId, request.SessionId!, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Stop：关闭在线行；Start 丢失时补建已结束行；迟到/重传 Stop 只做单调计数兜底。</summary>
    private async Task<long?> HandleStopAsync(
        int clientId,
        RadiusAccountingRequest request,
        IPAddress nasIpAddress,
        string? subjectId,
        DateTimeOffset now,
        string periodKey,
        CancellationToken cancellationToken)
    {
        int affected = await ApplyOnlineUpdateAsync(clientId, request, subjectId, now, close: true, cancellationToken).ConfigureAwait(false);
        if (affected > 0)
            return await FindSessionIdAsync(clientId, request.SessionId!, cancellationToken).ConfigureAwait(false);

        if (!await SessionExistsAsync(clientId, request.SessionId!, cancellationToken).ConfigureAwait(false))
        {
            DateTimeOffset? startedAt = request.SessionTime is > 0
                ? now.AddSeconds(-(long)request.SessionTime.Value)
                : null;
            string effectivePeriodKey = startedAt.HasValue
                ? BillingPeriod.GetPeriodKey(startedAt.Value, _timeZone)
                : periodKey;

            var session = new RadiusSession(clientId, request, nasIpAddress, subjectId, now, effectivePeriodKey, startedAt);
            (long? insertedId, DbUpdateException? insertError) = await TryInsertSessionAsync(session, cancellationToken).ConfigureAwait(false);
            if (insertedId.HasValue)
                return insertedId;

            affected = await ApplyOnlineUpdateAsync(clientId, request, subjectId, now, close: true, cancellationToken).ConfigureAwait(false);
            if (affected == 0 && insertError != null)
                throw insertError;
            if (affected > 0)
                return await FindSessionIdAsync(clientId, request.SessionId!, cancellationToken).ConfigureAwait(false);
        }

        await ApplyHistoricalUpdateAsync(clientId, request, now, cancellationToken).ConfigureAwait(false);
        return await FindSessionIdAsync(clientId, request.SessionId!, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 单调更新在线会话行（单条原子 UPDATE）。<paramref name="close"/> 为 true 时同时关闭会话。
    /// </summary>
    private async Task<int> ApplyOnlineUpdateAsync(
        int clientId,
        RadiusAccountingRequest request,
        string? subjectId,
        DateTimeOffset now,
        bool close,
        CancellationToken cancellationToken)
    {
        string sessionId = request.SessionId!;
        string? userName = request.UserName;
        string? callingStationId = request.CallingStationId;
        string? calledStationId = request.CalledStationId;
        string? nasIdentifier = request.NasIdentifier;
        string? sessionClass = request.SessionClass;

        bool hasInOctets = request.InputOctets.HasValue;
        long inOctets = request.InputOctets ?? 0;
        bool hasOutOctets = request.OutputOctets.HasValue;
        long outOctets = request.OutputOctets ?? 0;
        bool hasInPackets = request.InputPackets.HasValue;
        long inPackets = request.InputPackets ?? 0;
        bool hasOutPackets = request.OutputPackets.HasValue;
        long outPackets = request.OutputPackets ?? 0;
        bool hasSessionTime = request.SessionTime.HasValue;
        long sessionTime = request.SessionTime ?? 0;
        AccountingTerminateCause? terminateCause = request.TerminateCause;

        return await _dbContext.RadiusSessions
            .Where(s => s.ClientId == clientId && s.AcctSessionId == sessionId && s.Status == RadiusSessionStatus.Online)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.LastSeenAt, now)
                .SetProperty(x => x.UserName, x => userName ?? x.UserName)
                .SetProperty(x => x.CallingStationId, x => callingStationId ?? x.CallingStationId)
                .SetProperty(x => x.CalledStationId, x => calledStationId ?? x.CalledStationId)
                .SetProperty(x => x.NasIdentifier, x => nasIdentifier ?? x.NasIdentifier)
                .SetProperty(x => x.SessionClass, x => sessionClass ?? x.SessionClass)
                .SetProperty(x => x.SubjectId, x => subjectId ?? x.SubjectId)
                .SetProperty(x => x.InputOctets, x => hasInOctets && inOctets > x.InputOctets ? inOctets : x.InputOctets)
                .SetProperty(x => x.OutputOctets, x => hasOutOctets && outOctets > x.OutputOctets ? outOctets : x.OutputOctets)
                .SetProperty(x => x.InputPackets, x => hasInPackets && inPackets > x.InputPackets ? inPackets : x.InputPackets)
                .SetProperty(x => x.OutputPackets, x => hasOutPackets && outPackets > x.OutputPackets ? outPackets : x.OutputPackets)
                .SetProperty(x => x.SessionTime, x => hasSessionTime && sessionTime > x.SessionTime ? sessionTime : x.SessionTime)
                .SetProperty(x => x.Status, x => close ? RadiusSessionStatus.Closed : x.Status)
                .SetProperty(x => x.ClosedAt, x => close ? now : x.ClosedAt)
                .SetProperty(x => x.TerminateCause, x => close ? terminateCause ?? x.TerminateCause : x.TerminateCause),
                cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// 已结束/失效会话的单调计数兜底更新（迟到或重传的 Stop），不改变会话状态。
    /// </summary>
    private async Task<int> ApplyHistoricalUpdateAsync(
        int clientId,
        RadiusAccountingRequest request,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        string sessionId = request.SessionId!;

        bool hasInOctets = request.InputOctets.HasValue;
        long inOctets = request.InputOctets ?? 0;
        bool hasOutOctets = request.OutputOctets.HasValue;
        long outOctets = request.OutputOctets ?? 0;
        bool hasInPackets = request.InputPackets.HasValue;
        long inPackets = request.InputPackets ?? 0;
        bool hasOutPackets = request.OutputPackets.HasValue;
        long outPackets = request.OutputPackets ?? 0;
        bool hasSessionTime = request.SessionTime.HasValue;
        long sessionTime = request.SessionTime ?? 0;

        return await _dbContext.RadiusSessions
            .Where(s => s.ClientId == clientId && s.AcctSessionId == sessionId && s.Status != RadiusSessionStatus.Online)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.LastSeenAt, x => now > x.LastSeenAt ? now : x.LastSeenAt)
                .SetProperty(x => x.InputOctets, x => hasInOctets && inOctets > x.InputOctets ? inOctets : x.InputOctets)
                .SetProperty(x => x.OutputOctets, x => hasOutOctets && outOctets > x.OutputOctets ? outOctets : x.OutputOctets)
                .SetProperty(x => x.InputPackets, x => hasInPackets && inPackets > x.InputPackets ? inPackets : x.InputPackets)
                .SetProperty(x => x.OutputPackets, x => hasOutPackets && outPackets > x.OutputPackets ? outPackets : x.OutputPackets)
                .SetProperty(x => x.SessionTime, x => hasSessionTime && sessionTime > x.SessionTime ? sessionTime : x.SessionTime),
                cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>NAS 上报 Accounting-On/Off：把该 NAS 下的在线会话全部标为失效（Stale）。</summary>
    private async Task<long?> CloseOnlineSessionsAsync(
        int clientId,
        AccountingTerminateCause cause,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await _dbContext.RadiusSessions
            .Where(s => s.ClientId == clientId && s.Status == RadiusSessionStatus.Online)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, RadiusSessionStatus.Stale)
                .SetProperty(x => x.ClosedAt, now)
                .SetProperty(x => x.LastSeenAt, now)
                .SetProperty(x => x.TerminateCause, x => cause),
                cancellationToken)
            .ConfigureAwait(false);
        return null;
    }

    /// <summary>插入会话聚合行；唯一索引冲突（并发建行）时返回错误由调用方重试更新。</summary>
    private async Task<(long? Id, DbUpdateException? Error)> TryInsertSessionAsync(RadiusSession session, CancellationToken cancellationToken)
    {
        _dbContext.RadiusSessions.Add(session);
        try
        {
            await _dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return (session.Id, null);
        }
        catch (DbUpdateException ex)
        {
            _dbContext.Entry(session).State = EntityState.Detached;
            return (null, ex);
        }
    }

    private Task<bool> SessionExistsAsync(int clientId, string sessionId, CancellationToken cancellationToken)
        => _dbContext.RadiusSessions
            .AsNoTracking()
            .AnyAsync(s => s.ClientId == clientId && s.AcctSessionId == sessionId, cancellationToken);

    private Task<long?> FindSessionIdAsync(int clientId, string sessionId, CancellationToken cancellationToken)
        => _dbContext.RadiusSessions
            .AsNoTracking()
            .Where(s => s.ClientId == clientId && s.AcctSessionId == sessionId)
            .OrderByDescending(s => s.Id)
            .Select(s => (long?)s.Id)
            .FirstOrDefaultAsync(cancellationToken);
}
