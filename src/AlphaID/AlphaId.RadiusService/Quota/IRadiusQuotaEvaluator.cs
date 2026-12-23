using AlphaId.Radius;
using AlphaId.Radius.Quota;

namespace AlphaId.RadiusService.Quota;

/// <summary>
/// RADIUS 配额判定：认证成功（凭证校验通过）后、下发 Access-Accept 之前调用，
/// 按主体当前自然月用量与配额策略决定放行（可附加属性）、拒绝，或超限动作（限速 / 仅留认证页）。
/// </summary>
/// <remarks>
/// 该接口是 scoped 生命周期（最终依赖 DbContext）。实现见
/// <see cref="EfRadiusQuotaEvaluator"/>（生产）与 <see cref="InMemoryRadiusQuotaEvaluator"/>（测试/演示桩）。
/// </remarks>
public interface IRadiusQuotaEvaluator
{
    /// <summary>
    /// 评估指定主体的配额占用并给出判定结果。
    /// </summary>
    /// <param name="client">发起认证的 NAS 客户端（其能力决定限速 / 门户属性的编码方式）。</param>
    /// <param name="subjectId">归属主体（NaturalPerson.Id）；为 null 时不做限制。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    Task<RadiusQuotaOutcome> EvaluateAsync(RadiusClient client, string? subjectId, CancellationToken cancellationToken = default);
}
