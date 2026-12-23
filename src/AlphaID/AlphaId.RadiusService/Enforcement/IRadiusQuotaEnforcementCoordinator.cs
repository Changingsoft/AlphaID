namespace AlphaId.RadiusService.Enforcement;

/// <summary>
/// 配额超限执行协调器：在计费处理链路中调用，判定主体本期是否超限，
/// 超限且尚未执行时通过数据库条件更新占用执行权（多实例下只有一个实例成功）并投递执行任务。
/// </summary>
public interface IRadiusQuotaEnforcementCoordinator
{
    /// <summary>
    /// 尝试为指定主体本期协调一次超限执行（不超限、已执行、占用中或重试未到期时静默返回）。
    /// </summary>
    /// <param name="subjectId">主体标识（NaturalPerson.Id）；为 null 时忽略。</param>
    /// <param name="periodKey">计费周期键（yyyyMM）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    Task TryEnforceAsync(string? subjectId, string periodKey, CancellationToken cancellationToken = default);
}
