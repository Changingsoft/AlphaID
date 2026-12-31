using System.Collections.Concurrent;

namespace AlphaIdPlatform.Oidc;

/// <summary>
/// <see cref="IPairwiseSubjectService"/> 的默认实现。
/// </summary>
/// <param name="store">映射存储。</param>
public class PairwiseSubjectService(IPairwiseSubjectStore store) : IPairwiseSubjectService
{
    private readonly ConcurrentDictionary<(string ClientId, string SubjectId), string> _cache = new();

    internal TimeProvider TimeProvider { get; set; } = TimeProvider.System;

    /// <inheritdoc />
    public IQueryable<PairwiseSubject> PairwiseSubjects => store.PairwiseSubjects;

    /// <inheritdoc />
    public async Task<string> GetSubjectIdAsync(string clientId,
        string? salt,
        string localSubjectId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientId);
        ArgumentException.ThrowIfNullOrWhiteSpace(localSubjectId);

        // 盐为空即 public：直接使用本地主体标识，不读写映射表。
        if (string.IsNullOrWhiteSpace(salt))
            return localSubjectId;

        (string, string) key = (clientId, localSubjectId);
        if (_cache.TryGetValue(key, out string? cached))
            return cached;

        DateTimeOffset now = TimeProvider.GetUtcNow();
        PairwiseSubject? existing = await store.FindActiveAsync(clientId, localSubjectId, cancellationToken);
        string result;
        if (existing != null)
        {
            result = existing.PairwiseSubjectId;
            await store.TouchAsync(existing.Id, now, cancellationToken);
        }
        else
        {
            PairwiseSubject entry = new()
            {
                ClientId = clientId,
                SubjectId = localSubjectId,
                PairwiseSubjectId = PairwiseSubjectIdGenerator.Compute(salt, clientId, localSubjectId),
                Algorithm = PairwiseSubjectIdGenerator.AlgorithmV1,
                CreatedAt = now,
                LastIssuedAt = now,
            };

            if (await store.TryCreateAsync(entry, cancellationToken))
            {
                result = entry.PairwiseSubjectId;
            }
            else
            {
                // 并发首次签发：唯一索引冲突后重读已有活跃映射。
                PairwiseSubject? raced = await store.FindActiveAsync(clientId, localSubjectId, cancellationToken)
                    ?? throw new InvalidOperationException($"客户端 {clientId} 的用户 {localSubjectId} 无法创建或读取结对标识。");
                result = raced.PairwiseSubjectId;
                await store.TouchAsync(raced.Id, now, cancellationToken);
            }
        }

        _cache[key] = result;
        return result;
    }

    /// <inheritdoc />
    public async Task<string?> ResolveLocalSubjectIdAsync(string clientId,
        string pairwiseSubjectId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(pairwiseSubjectId))
            return null;

        PairwiseSubject? mapping = await store.FindActiveByPairwiseSubjectIdAsync(clientId, pairwiseSubjectId, cancellationToken);
        return mapping?.SubjectId;
    }

    /// <inheritdoc />
    public async Task<int> ResetClientAsync(string clientId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientId);

        int count = await store.ResetClientAsync(clientId, TimeProvider.GetUtcNow(), cancellationToken);
        _cache.Clear();
        return count;
    }
}
