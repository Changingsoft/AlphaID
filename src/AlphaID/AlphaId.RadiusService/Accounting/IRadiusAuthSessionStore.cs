using AlphaId.Radius;
using AlphaId.Radius.Accounting;

namespace AlphaId.RadiusService.Accounting;

/// <summary>
/// RADIUS 认证会话存储与准入抽象：认证成功（凭证校验通过且配额放行）后调用，
/// 校验并发终端上限、写入认证会话记录（并发名额预留）并返回下发给 NAS 的 Class 属性值，
/// 供后续计费报文按 Class 反查归属主体（RFC 2865 §5.25）。
/// </summary>
/// <remarks>
/// 该接口是 scoped 生命周期（最终依赖 DbContext）。实现见
/// <see cref="EfRadiusAuthSessionStore"/>（生产）与 <see cref="InMemoryRadiusAuthSessionStore"/>（测试/演示桩）。
/// </remarks>
public interface IRadiusAuthSessionStore
{
    /// <summary>
    /// 认证准入：检查主体并发终端上限，通过则写入认证会话预留并返回 Class；超限则拒绝。
    /// </summary>
    /// <param name="client">发起认证的 NAS 客户端。</param>
    /// <param name="authMethod">本次认证使用的认证方式。</param>
    /// <param name="userName">用户名（User-Name）。</param>
    /// <param name="callingStationId">主叫站标识（通常是终端 MAC）。</param>
    /// <param name="subjectId">归属主体（NaturalPerson.Id）；无法识别时为 null。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>准入结果：通过时带 Class 属性值，拒绝时带提示消息。</returns>
    Task<RadiusAuthAdmission> AdmitAsync(
        RadiusClient client,
        RadiusAuthenticationMethod authMethod,
        string? userName,
        string? callingStationId,
        string? subjectId,
        CancellationToken cancellationToken = default);
}
