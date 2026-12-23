using AlphaId.EntityFramework;
using AlphaId.Radius;
using AlphaId.Radius.Accounting;
using AlphaId.Radius.Authentication;

namespace AlphaId.RadiusService.Accounting;

/// <summary>
/// 基于 EF Core 的认证会话存储：认证成功时把 Class 属性值、认证方式与归属主体
/// （<c>NaturalPerson.Id</c>；MAB 设备为其归属人 <see cref="RadiusDevice.SubjectId"/>）写入
/// <see cref="RadiusDbContext.RadiusAuthSessions"/>。
/// </summary>
/// <remarks>
/// scoped 生命周期（依赖 scoped 的 <see cref="RadiusDbContext"/>）。归属主体由调用方经
/// <see cref="IRadiusSubjectResolver"/> 解析后传入，避免重复查询身份库。
/// </remarks>
public sealed class EfRadiusAuthSessionStore(RadiusDbContext dbContext) : IRadiusAuthSessionStore
{
    private readonly RadiusDbContext _dbContext = dbContext;

    /// <inheritdoc />
    public async Task<string> CreateAsync(
        RadiusClient client,
        RadiusAuthenticationMethod authMethod,
        string? userName,
        string? callingStationId,
        string? subjectId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);

        // 终端 MAC 归一化保存：优先 Calling-Station-Id，其次 User-Name（部分 NAS 的 MAB 把 MAC 放在用户名里）。
        string? station = callingStationId;
        if (MacAuthenticator.TryNormalizeMac(callingStationId, out string normalizedStation))
            station = normalizedStation;
        else if (MacAuthenticator.TryNormalizeMac(userName, out string normalizedUserName))
            station = normalizedUserName;

        string authClass = RadiusAuthSession.NewAuthClass();
        var session = new RadiusAuthSession(
            authClass,
            client.Id,
            authMethod,
            userName,
            station,
            subjectId,
            DateTimeOffset.UtcNow);
        _dbContext.RadiusAuthSessions.Add(session);
        await _dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return authClass;
    }
}
