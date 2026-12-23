using AlphaId.Radius.CoA;

namespace AlphaId.RadiusService.Enforcement;

/// <summary>
/// 配额执行处理器：对超限主体的在线会话发送 Disconnect-Request / CoA-Request 并落审计与状态；
/// 也提供管理界面手动强制下线单个会话。
/// </summary>
public interface IRadiusEnforcementProcessor
{
    /// <summary>
    /// 处理一个配额超限执行任务：按策略动作与 NAS 能力对在线会话执行断开或限速 CoA。
    /// </summary>
    Task ProcessAsync(RadiusEnforcementJob job, CancellationToken cancellationToken = default);

    /// <summary>
    /// 手动强制下线一个在线会话（管理界面调用）。
    /// </summary>
    /// <param name="radiusSessionId">会话聚合记录标识（<see cref="AlphaId.Radius.Accounting.RadiusSession.Id"/>）。</param>
    Task<RadiusCoAResult> DisconnectSessionAsync(long radiusSessionId, CancellationToken cancellationToken = default);
}
