namespace AlphaId.Radius.Quota;

/// <summary>
/// 主体在某计费周期的「超限执行状态」：记录谁占用了执行权、执行次数、是否已成功、失败重试时间。
/// </summary>
/// <remarks>
/// <para>
/// 多实例下，计费事件可能落在任意实例上；每个超限周期只应由一个实例执行主动执行动作
/// （断开 / CoA 限速），故通过「条件 UPDATE 占用（EnforcementClaimed 0→1）+ 已成功标记」保证
/// 至多一个实例占用；失败时释放占用并设置 <see cref="NextRetryAt"/> 由巡检重试。
/// </para>
/// <para>
/// 时间字段均为 UTC 的 <see cref="DateTime"/>（SQL Server datetime2 / SQLite 文本均可比较）。
/// </para>
/// </remarks>
public class RadiusQuotaState
{
    /// <summary>for persistence.</summary>
    protected RadiusQuotaState()
    {
    }

    /// <summary>
    /// 创建某主体某周期的执行状态行。
    /// </summary>
    /// <param name="subjectId">主体标识（NaturalPerson.Id）。</param>
    /// <param name="periodKey">计费周期键（yyyyMM）。</param>
    /// <param name="nowUtc">当前 UTC 时间。</param>
    public RadiusQuotaState(string subjectId, string periodKey, DateTime nowUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subjectId);
        ArgumentException.ThrowIfNullOrWhiteSpace(periodKey);

        SubjectId = subjectId;
        PeriodKey = periodKey;
        WhenCreated = nowUtc;
        WhenUpdated = nowUtc;
    }

    /// <summary>记录标识。</summary>
    public long Id { get; protected set; }

    /// <summary>主体标识（<c>NaturalPerson.Id</c>）。</summary>
    public string SubjectId { get; protected set; } = null!;

    /// <summary>计费周期键（yyyyMM）。</summary>
    public string PeriodKey { get; protected set; } = null!;

    /// <summary>是否已被某个实例占用（true 且 <see cref="LastEnforcedAt"/> 为空表示执行中）。</summary>
    public bool EnforcementClaimed { get; set; }

    /// <summary>最近一次占用时间（UTC）。</summary>
    public DateTime? ClaimedAt { get; set; }

    /// <summary>最近一次执行成功的时间（UTC）；非空表示本期已完成执行。</summary>
    public DateTime? LastEnforcedAt { get; set; }

    /// <summary>累计占用（尝试执行）次数。</summary>
    public int EnforcementAttempts { get; set; }

    /// <summary>下次允许重试的时间（UTC）。</summary>
    public DateTime? NextRetryAt { get; set; }

    /// <summary>最近一次执行失败原因。</summary>
    public string? LastError { get; set; }

    /// <summary>创建时间（UTC）。</summary>
    public DateTime WhenCreated { get; protected set; }

    /// <summary>最后修改时间（UTC）。</summary>
    public DateTime WhenUpdated { get; set; }
}
