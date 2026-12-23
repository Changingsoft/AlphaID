using AlphaId.EntityFramework;
using AlphaId.Radius;
using AlphaId.Radius.Accounting;
using AlphaId.Radius.Quota;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AlphaId.RadiusService.Quota;

/// <summary>
/// 基于 EF Core 的配额判定：读取主体策略与本期（自然月）上下行用量，输出放行/拒绝及附加属性。
/// </summary>
/// <remarks>
/// <para>
/// 用量口径：对本主体本期所有 <see cref="RadiusSession"/>（含在线会话当前累计值）按方向求和；
/// 上下行分别与各自阈值比较，任一方向达到阈值即视为超限。跨月自动从零开始（按 <c>PeriodKey</c> 过滤）。
/// </para>
/// <para>
/// 放行时：配有启用策略的主体一律附带 <c>Session-Timeout</c>（<see cref="RadiusServerOptions.ReauthIntervalSeconds"/>），
/// 作为不支持 CoA 的 NAS 的重认证兜底，让策略最迟在一个周期内收敛；超限后按策略动作生成
/// 限速 / 门户属性，NAS 不支持或策略缺少必要参数时降级为拒绝。
/// </para>
/// </remarks>
public sealed class EfRadiusQuotaEvaluator(RadiusDbContext dbContext, IOptions<RadiusServerOptions> options) : IRadiusQuotaEvaluator
{
    /// <summary>超限且策略动作为拒绝（或动作无法在 NAS 上表达而降级）时返回的提示消息。</summary>
    public const string QuotaExceededMessage = "用量已超出配额";

    private readonly RadiusDbContext _dbContext = dbContext;
    private readonly RadiusServerOptions _options = options.Value;
    private readonly TimeZoneInfo _timeZone = BillingPeriod.ResolveTimeZone(options.Value.BillingTimeZoneId);

    /// <inheritdoc />
    public async Task<RadiusQuotaOutcome> EvaluateAsync(RadiusClient client, string? subjectId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);

        if (string.IsNullOrWhiteSpace(subjectId))
            return RadiusQuotaOutcome.Allow();

        RadiusQuotaPolicy? policy = await _dbContext.RadiusQuotaPolicies
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.SubjectId == subjectId && p.Enabled, cancellationToken)
            .ConfigureAwait(false);
        if (policy == null)
            return RadiusQuotaOutcome.Allow();

        var attributes = new List<RadiusAttribute>();
        if (_options.ReauthIntervalSeconds > 0)
            attributes.Add(RadiusQuotaAttributeBuilder.BuildSessionTimeout(_options.ReauthIntervalSeconds));

        string periodKey = BillingPeriod.GetPeriodKey(DateTimeOffset.UtcNow, _timeZone);
        IQueryable<RadiusSession> query = _dbContext.RadiusSessions
            .AsNoTracking()
            .Where(s => s.SubjectId == subjectId && s.PeriodKey == periodKey);

        long uplink = await query.SumAsync(s => s.InputOctets, cancellationToken).ConfigureAwait(false);
        long downlink = await query.SumAsync(s => s.OutputOctets, cancellationToken).ConfigureAwait(false);

        if (!policy.IsOverLimit(uplink, downlink))
            return RadiusQuotaOutcome.Allow(attributes);

        switch (policy.Action)
        {
            case QuotaAction.Throttle:
            {
                IReadOnlyList<RadiusAttribute>? throttle = RadiusQuotaAttributeBuilder.BuildThrottleAttributes(client, policy);
                if (throttle == null)
                    return RadiusQuotaOutcome.Reject(QuotaExceededMessage);

                attributes.AddRange(throttle);
                return RadiusQuotaOutcome.Allow(attributes);
            }

            case QuotaAction.PortalOnly:
            {
                IReadOnlyList<RadiusAttribute>? portal = RadiusQuotaAttributeBuilder.BuildPortalAttributes(client, policy);
                if (portal == null)
                    return RadiusQuotaOutcome.Reject(QuotaExceededMessage);

                attributes.AddRange(portal);
                return RadiusQuotaOutcome.Allow(attributes);
            }

            case QuotaAction.Reject:
            default:
                return RadiusQuotaOutcome.Reject(QuotaExceededMessage);
        }
    }
}
