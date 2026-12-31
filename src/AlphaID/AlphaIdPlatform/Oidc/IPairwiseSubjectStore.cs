namespace AlphaIdPlatform.Oidc;

/// <summary>
/// 结对主体标识映射的存储抽象。
/// </summary>
public interface IPairwiseSubjectStore
{
    /// <summary>
    /// 全部映射（含已重置的历史记录），用于查询与审计。
    /// </summary>
    IQueryable<PairwiseSubject> PairwiseSubjects { get; }

    /// <summary>
    /// 查找指定客户端与本地用户的活跃映射。
    /// </summary>
    /// <param name="clientId">客户端标识。</param>
    /// <param name="subjectId">本地主体标识。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>活跃映射；不存在时返回 <see langword="null"/>。</returns>
    Task<PairwiseSubject?> FindActiveAsync(string clientId, string subjectId, CancellationToken cancellationToken = default);

    /// <summary>
    /// 按结对值反查活跃映射。
    /// </summary>
    /// <param name="clientId">客户端标识。</param>
    /// <param name="pairwiseSubjectId">结对值。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>活跃映射；不存在时返回 <see langword="null"/>。</returns>
    Task<PairwiseSubject?> FindActiveByPairwiseSubjectIdAsync(string clientId, string pairwiseSubjectId, CancellationToken cancellationToken = default);

    /// <summary>
    /// 尝试插入新映射；唯一索引冲突（并发首次签发）时返回 <see langword="false"/>。
    /// </summary>
    /// <param name="entry">待插入的映射。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>插入成功返回 <see langword="true"/>；冲突返回 <see langword="false"/>。</returns>
    Task<bool> TryCreateAsync(PairwiseSubject entry, CancellationToken cancellationToken = default);

    /// <summary>
    /// 更新指定活跃映射的最近签发时间。
    /// </summary>
    /// <param name="id">映射主键。</param>
    /// <param name="when">签发时间（UTC）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    Task TouchAsync(int id, DateTimeOffset when, CancellationToken cancellationToken = default);

    /// <summary>
    /// 软失效指定客户端的所有活跃映射（设置 <see cref="PairwiseSubject.ResetAt"/>）。
    /// </summary>
    /// <param name="clientId">客户端标识。</param>
    /// <param name="when">重置时间（UTC）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>被重置的记录数。</returns>
    Task<int> ResetClientAsync(string clientId, DateTimeOffset when, CancellationToken cancellationToken = default);
}
