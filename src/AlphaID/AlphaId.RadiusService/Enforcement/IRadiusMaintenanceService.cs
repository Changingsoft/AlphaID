namespace AlphaId.RadiusService.Enforcement;

/// <summary>
/// 周期巡检服务：清理超时无更新的在线会话（Stale）、回收超时的配额执行占用、重试到期未成功的执行任务。
/// </summary>
public interface IRadiusMaintenanceService
{
    /// <summary>执行一轮巡检。</summary>
    Task RunOnceAsync(CancellationToken cancellationToken = default);
}
