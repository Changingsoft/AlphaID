using AlphaId.Radius;
using AlphaId.Radius.Quota;

namespace AlphaId.RadiusService.Quota;

/// <summary>
/// 内存配额判定器：用于测试与演示。默认始终放行且不附加属性；
/// 可通过构造参数注入自定义判定逻辑。
/// </summary>
public sealed class InMemoryRadiusQuotaEvaluator : IRadiusQuotaEvaluator
{
    private readonly Func<RadiusClient, string?, RadiusQuotaOutcome>? _evaluate;

    /// <summary>
    /// 创建内存配额判定器。
    /// </summary>
    /// <param name="evaluate">自定义判定函数；为 null 时始终放行。</param>
    public InMemoryRadiusQuotaEvaluator(Func<RadiusClient, string?, RadiusQuotaOutcome>? evaluate = null)
    {
        _evaluate = evaluate;
    }

    /// <inheritdoc />
    public Task<RadiusQuotaOutcome> EvaluateAsync(RadiusClient client, string? subjectId, CancellationToken cancellationToken = default)
        => Task.FromResult(_evaluate?.Invoke(client, subjectId) ?? RadiusQuotaOutcome.Allow());
}
