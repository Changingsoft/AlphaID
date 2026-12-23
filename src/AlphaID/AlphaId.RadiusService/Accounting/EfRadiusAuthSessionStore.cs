using AlphaId.EntityFramework;
using AlphaId.Radius;
using AlphaId.Radius.Accounting;
using AlphaId.Radius.Authentication;
using AlphaIdPlatform.Identity;
using IdSubjects;
using Microsoft.EntityFrameworkCore;

namespace AlphaId.RadiusService.Accounting;

/// <summary>
/// 基于 EF Core 的认证会话存储：认证成功时把 Class 属性值、认证方式与归属主体
/// （<see cref="NaturalPerson"/>.Id；MAB 设备取 <see cref="RadiusDevice.SubjectId"/>）写入
/// <see cref="RadiusDbContext.RadiusAuthSessions"/>。
/// </summary>
/// <remarks>
/// scoped 生命周期（依赖 scoped 的 <see cref="RadiusDbContext"/> 与用户管理器）。
/// </remarks>
public sealed class EfRadiusAuthSessionStore(
    RadiusDbContext dbContext,
    ApplicationUserManager<NaturalPerson> userManager) : IRadiusAuthSessionStore
{
    private readonly RadiusDbContext _dbContext = dbContext;
    private readonly ApplicationUserManager<NaturalPerson> _userManager = userManager;

    /// <inheritdoc />
    public async Task<string> CreateAsync(
        RadiusClient client,
        RadiusAuthenticationMethod authMethod,
        string? userName,
        string? callingStationId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);

        // 归一化终端 MAC：优先 Calling-Station-Id，其次 User-Name（部分 NAS 的 MAB 把 MAC 放在用户名里）。
        string? mac = null;
        if (MacAuthenticator.TryNormalizeMac(callingStationId, out string normalizedStation))
            mac = normalizedStation;
        else if (MacAuthenticator.TryNormalizeMac(userName, out string normalizedUserName))
            mac = normalizedUserName;

        string? subjectId = null;
        if (authMethod == RadiusAuthenticationMethod.Mab)
        {
            // MAB：按设备归属人计入个人用量；未分配归属人的设备不计入任何主体。
            if (mac != null)
            {
                subjectId = await _dbContext.RadiusDevices
                    .AsNoTracking()
                    .Where(d => d.MacAddress == mac)
                    .Select(d => d.SubjectId)
                    .FirstOrDefaultAsync(cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        else if (!string.IsNullOrWhiteSpace(userName))
        {
            NaturalPerson? user = await _userManager.FindByNameAsync(userName).ConfigureAwait(false);
            subjectId = user?.Id;
        }

        string authClass = RadiusAuthSession.NewAuthClass();
        var session = new RadiusAuthSession(
            authClass,
            client.Id,
            authMethod,
            userName,
            mac ?? callingStationId,
            subjectId,
            DateTimeOffset.UtcNow);
        _dbContext.RadiusAuthSessions.Add(session);
        await _dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return authClass;
    }
}
