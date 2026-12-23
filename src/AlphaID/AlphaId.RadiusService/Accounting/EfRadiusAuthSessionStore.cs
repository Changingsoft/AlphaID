using AlphaId.EntityFramework;
using AlphaId.Radius;
using AlphaId.Radius.Accounting;
using AlphaId.Radius.Authentication;
using AlphaId.Radius.Quota;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using System.Data;

namespace AlphaId.RadiusService.Accounting;

/// <summary>
/// 基于 EF Core 的认证会话存储与并发终端准入。
/// </summary>
/// <remarks>
/// <para>
/// 认证准入在可串行化事务（<see cref="IsolationLevel.Serializable"/>）中完成「统计名额 → 写入预留」：
/// 多实例并发认证同一主体时由数据库的串行化范围锁保证不会同时越过上限
/// （SQL Server 对 SubjectId 索引范围加锁；SQLite 测试环境为单写事务）。
/// </para>
/// <para>
/// 名额口径：主体当前在线会话的去重终端 MAC（无 MAC 的会话各自占 1 个名额，剔除已超时未清理的失效会话）
/// + 尚未绑定到在线会话的有效预留（<see cref="RadiusAuthSession.ReservationExpiresAt"/> 未过期且其
/// Class 不在在线会话的 SessionClass 中）。同一 MAC 重新认证（漫游 / 重连）视为替换自身，不占新名额。
/// </para>
/// </remarks>
public sealed class EfRadiusAuthSessionStore(RadiusDbContext dbContext, IOptions<RadiusServerOptions> options) : IRadiusAuthSessionStore
{
    private readonly RadiusDbContext _dbContext = dbContext;
    private readonly int _reservationTtlSeconds = Math.Max(1, options.Value.ConcurrencyReservationTtlSeconds);
    private readonly int _interimIntervalSeconds = Math.Max(1, options.Value.AccountingInterimIntervalSeconds > 0 ? options.Value.AccountingInterimIntervalSeconds : 60);
    private readonly double _staleFactor = options.Value.StaleSessionFactor > 0 ? options.Value.StaleSessionFactor : 3;

    /// <summary>并发终端超限时返回的提示消息模板。</summary>
    public const string TerminalLimitReachedMessageFormat = "并发终端数已达上限（{0}）。";

    /// <inheritdoc />
    public async Task<RadiusAuthAdmission> AdmitAsync(
        RadiusClient client,
        RadiusAuthenticationMethod authMethod,
        string? userName,
        string? callingStationId,
        string? subjectId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);

        // 终端 MAC 归一化保存：优先 Calling-Station-Id，其次 User-Name（部分 NAS 的 MAB 把 MAC 放在用户名里）。
        string? station = callingStationId;
        string? terminalKey = null;
        if (MacAuthenticator.TryNormalizeMac(callingStationId, out string normalizedStation))
        {
            station = normalizedStation;
            terminalKey = normalizedStation;
        }
        else if (MacAuthenticator.TryNormalizeMac(userName, out string normalizedUserName))
        {
            station = normalizedUserName;
            terminalKey = normalizedUserName;
        }

        DateTime nowUtc = DateTime.UtcNow;
        DateTime reservationExpiresAt = nowUtc.AddSeconds(_reservationTtlSeconds);

        await using var transaction = await _dbContext.Database
            .BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken)
            .ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(subjectId))
        {
            RadiusQuotaPolicy? policy = await _dbContext.RadiusQuotaPolicies
                .AsNoTracking()
                .FirstOrDefaultAsync(p => p.SubjectId == subjectId && p.Enabled, cancellationToken)
                .ConfigureAwait(false);
            int? maxTerminals = policy?.MaxConcurrentTerminals;

            if (maxTerminals is > 0)
            {
                DateTimeOffset staleBefore = new DateTimeOffset(nowUtc, TimeSpan.Zero).AddSeconds(-_interimIntervalSeconds * _staleFactor);

                var onlineSessions = await _dbContext.RadiusSessions
                    .AsNoTracking()
                    .Where(s => s.SubjectId == subjectId && s.Status == RadiusSessionStatus.Online)
                    .Select(s => new OnlineSessionProbe
                    {
                        Id = s.Id,
                        CallingStationId = s.CallingStationId,
                        SessionClass = s.SessionClass,
                        LastSeenAt = s.LastSeenAt,
                    })
                    .ToListAsync(cancellationToken)
                    .ConfigureAwait(false);

                var boundClasses = new HashSet<string>(StringComparer.Ordinal);
                var terminals = new HashSet<string>(StringComparer.Ordinal);
                foreach (OnlineSessionProbe session in onlineSessions)
                {
                    // 已超时但巡检尚未清理的失效会话不占用名额。
                    if (session.LastSeenAt < staleBefore)
                        continue;

                    if (!string.IsNullOrEmpty(session.SessionClass))
                        boundClasses.Add(session.SessionClass!);

                    terminals.Add(TerminalKeyOf(session.CallingStationId) ?? $"session:{session.Id}");
                }

                var pendingReservations = await _dbContext.RadiusAuthSessions
                    .AsNoTracking()
                    .Where(a => a.SubjectId == subjectId && a.ReservationExpiresAt != null && a.ReservationExpiresAt > nowUtc)
                    .Select(a => new ReservationProbe { AuthClass = a.AuthClass, CallingStationId = a.CallingStationId })
                    .ToListAsync(cancellationToken)
                    .ConfigureAwait(false);

                foreach (ReservationProbe reservation in pendingReservations)
                {
                    // 已绑定到在线计费会话的预留由在线会话计入，避免重复计数。
                    if (boundClasses.Contains(reservation.AuthClass))
                        continue;

                    terminals.Add(TerminalKeyOf(reservation.CallingStationId) ?? $"auth:{reservation.AuthClass}");
                }

                bool terminalAlreadyPresent = terminalKey != null && terminals.Contains(terminalKey);
                if (!terminalAlreadyPresent && terminals.Count >= maxTerminals.Value)
                {
                    await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                    return RadiusAuthAdmission.Rejected(string.Format(TerminalLimitReachedMessageFormat, maxTerminals.Value));
                }
            }
        }

        string authClass = RadiusAuthSession.NewAuthClass();
        var newSession = new RadiusAuthSession(
            authClass,
            client.Id,
            authMethod,
            userName,
            station,
            subjectId,
            DateTimeOffset.UtcNow,
            reservationExpiresAt);
        _dbContext.RadiusAuthSessions.Add(newSession);
        await _dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return RadiusAuthAdmission.Approved(authClass);
    }

    private static string? TerminalKeyOf(string? callingStationId)
        => MacAuthenticator.TryNormalizeMac(callingStationId, out string mac) ? mac : null;

    private sealed class OnlineSessionProbe
    {
        public long Id { get; set; }

        public string? CallingStationId { get; set; }

        public string? SessionClass { get; set; }

        public DateTimeOffset LastSeenAt { get; set; }
    }

    private sealed class ReservationProbe
    {
        public string AuthClass { get; set; } = null!;

        public string? CallingStationId { get; set; }
    }
}
