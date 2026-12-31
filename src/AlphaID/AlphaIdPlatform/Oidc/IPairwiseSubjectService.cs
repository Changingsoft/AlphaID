namespace AlphaIdPlatform.Oidc;

/// <summary>
/// 结对主体标识服务：签发时的取值/创建、反查以及管理端重置。
/// </summary>
public interface IPairwiseSubjectService
{
    /// <summary>
    /// 取得（必要时创建并持久化）用户在指定客户端下的 <c>sub</c>。
    /// </summary>
    /// <param name="clientId">客户端标识。</param>
    /// <param name="salt">客户端盐；为空时表示 public，直接返回 <paramref name="localSubjectId"/>。</param>
    /// <param name="localSubjectId">本地主体标识（<c>NaturalPerson.Id</c>）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>写入令牌的 <c>sub</c>。</returns>
    Task<string> GetSubjectIdAsync(string clientId, string? salt, string localSubjectId, CancellationToken cancellationToken = default);

    /// <summary>
    /// 由客户端标识与结对 <c>sub</c> 反查活跃的本地主体标识。
    /// </summary>
    /// <param name="clientId">客户端标识。</param>
    /// <param name="pairwiseSubjectId">令牌中的 <c>sub</c>。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>本地主体标识；无活跃映射（含已重置）时返回 <see langword="null"/>。</returns>
    Task<string?> ResolveLocalSubjectIdAsync(string clientId, string pairwiseSubjectId, CancellationToken cancellationToken = default);

    /// <summary>
    /// 按客户端整体重置结对映射（软失效），保留历史行用于审计。
    /// </summary>
    /// <param name="clientId">客户端标识。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>被重置的映射数量。</returns>
    Task<int> ResetClientAsync(string clientId, CancellationToken cancellationToken = default);

    /// <summary>
    /// 全部映射（含已重置历史），供管理端查询与审计。
    /// </summary>
    IQueryable<PairwiseSubject> PairwiseSubjects { get; }
}
