using AlphaId.Radius;
using AlphaId.Radius.Accounting;

namespace AlphaId.RadiusService.Accounting;

/// <summary>
/// RADIUS 认证会话存储抽象：认证成功时为本次认证创建一条记录，生成并返回下发给 NAS 的
/// Class 属性值，供后续计费报文按 Class 反查归属主体（RFC 2865 §5.25）。
/// </summary>
/// <remarks>
/// 该接口是 scoped 生命周期（最终依赖 DbContext）。实现见
/// <see cref="EfRadiusAuthSessionStore"/>（生产）与 <see cref="InMemoryRadiusAuthSessionStore"/>（测试/演示桩）。
/// </remarks>
public interface IRadiusAuthSessionStore
{
    /// <summary>
    /// 创建一条认证会话记录并返回 Class 属性值。
    /// </summary>
    /// <param name="client">发起认证的 NAS 客户端。</param>
    /// <param name="authMethod">本次认证使用的认证方式。</param>
    /// <param name="userName">用户名（User-Name）。</param>
    /// <param name="callingStationId">主叫站标识（通常是终端 MAC）。</param>
    /// <param name="subjectId">归属主体（NaturalPerson.Id）；无法识别时为 null。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>下发给 NAS 的 Class 属性值（<c>auth-</c> + 32 位十六进制）。</returns>
    Task<string> CreateAsync(
        RadiusClient client,
        RadiusAuthenticationMethod authMethod,
        string? userName,
        string? callingStationId,
        string? subjectId,
        CancellationToken cancellationToken = default);
}
