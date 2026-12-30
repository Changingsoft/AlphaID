namespace AlphaIdPlatform.Oidc;

/// <summary>
/// 客户端（依赖方）与用户之间的结对主体标识映射。
/// </summary>
/// <remarks>
/// 同一用户在不同客户端下得到不同的 <see cref="PairwiseSubjectId"/>；<see cref="ResetAt"/> 为空表示活跃，
/// 非空表示已被重置（软失效，仅保留用于审计）。
/// </remarks>
public class PairwiseSubject
{
    /// <summary>
    /// 主键。
    /// </summary>
    public int Id { get; set; }

    /// <summary>
    /// 依赖方客户端标识（Duende <c>Client.ClientId</c>）。
    /// </summary>
    public string ClientId { get; set; } = null!;

    /// <summary>
    /// 本地主体标识（<c>NaturalPerson.Id</c>）。
    /// </summary>
    public string SubjectId { get; set; } = null!;

    /// <summary>
    /// 该用户在该客户端下的结对 <c>sub</c> 值。
    /// </summary>
    public string PairwiseSubjectId { get; set; } = null!;

    /// <summary>
    /// 生成该值所使用的算法版本。
    /// </summary>
    public string Algorithm { get; set; } = PairwiseSubjectIdGenerator.AlgorithmV1;

    /// <summary>
    /// 首次生成时间。
    /// </summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>
    /// 最近一次用于签发令牌的时间。
    /// </summary>
    public DateTimeOffset LastIssuedAt { get; set; }

    /// <summary>
    /// 重置时间；为空表示活跃。
    /// </summary>
    public DateTimeOffset? ResetAt { get; set; }
}
