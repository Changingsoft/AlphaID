namespace AlphaId.RadiusService.Enforcement;

/// <summary>
/// 配额超限执行任务：某主体某计费周期需要对其在线会话执行断开 / 限速。
/// </summary>
/// <param name="SubjectId">主体标识（NaturalPerson.Id）。</param>
/// <param name="PeriodKey">计费周期键（yyyyMM）。</param>
public sealed record RadiusEnforcementJob(string SubjectId, string PeriodKey);
