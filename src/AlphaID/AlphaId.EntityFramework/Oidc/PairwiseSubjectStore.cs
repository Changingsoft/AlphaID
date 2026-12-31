using AlphaIdPlatform.Oidc;
using Microsoft.EntityFrameworkCore;

namespace AlphaId.EntityFramework.Oidc;

/// <summary>
/// 基于 <see cref="AlphaIdDbContext"/> 的结对主体标识映射存储。
/// </summary>
/// <param name="dbContext">业务数据库上下文。</param>
public class PairwiseSubjectStore(AlphaIdDbContext dbContext) : IPairwiseSubjectStore
{
    /// <inheritdoc />
    public IQueryable<PairwiseSubject> PairwiseSubjects => dbContext.PairwiseSubjects;

    /// <inheritdoc />
    public async Task<PairwiseSubject?> FindActiveAsync(string clientId,
        string subjectId,
        CancellationToken cancellationToken = default)
    {
        return await dbContext.PairwiseSubjects
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.ClientId == clientId && p.SubjectId == subjectId && p.ResetAt == null,
                cancellationToken);
    }

    /// <inheritdoc />
    public async Task<PairwiseSubject?> FindActiveByPairwiseSubjectIdAsync(string clientId,
        string pairwiseSubjectId,
        CancellationToken cancellationToken = default)
    {
        return await dbContext.PairwiseSubjects
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.ClientId == clientId && p.PairwiseSubjectId == pairwiseSubjectId && p.ResetAt == null,
                cancellationToken);
    }

    /// <inheritdoc />
    public async Task<bool> TryCreateAsync(PairwiseSubject entry, CancellationToken cancellationToken = default)
    {
        dbContext.PairwiseSubjects.Add(entry);
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException)
        {
            dbContext.Entry(entry).State = EntityState.Detached;
            return false;
        }
    }

    /// <inheritdoc />
    public async Task TouchAsync(int id, DateTimeOffset when, CancellationToken cancellationToken = default)
    {
        await dbContext.PairwiseSubjects
            .Where(p => p.Id == id && p.ResetAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(p => p.LastIssuedAt, when), cancellationToken);
    }

    /// <inheritdoc />
    public async Task<int> ResetClientAsync(string clientId, DateTimeOffset when, CancellationToken cancellationToken = default)
    {
        return await dbContext.PairwiseSubjects
            .Where(p => p.ClientId == clientId && p.ResetAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(p => p.ResetAt, when), cancellationToken);
    }
}
