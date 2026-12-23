using AlphaId.EntityFramework;
using AlphaId.Radius.Accounting;
using AlphaId.Radius.Authentication;
using AlphaIdPlatform.Identity;
using IdSubjects;
using Microsoft.EntityFrameworkCore;

namespace AlphaId.RadiusService.Accounting;

/// <summary>
/// 基于 AlphaID 身份库与 RADIUS 设备表的归属主体解析。
/// </summary>
/// <remarks>
/// 密码类认证按用户名查询 <see cref="NaturalPerson"/> 取 Id；
/// MAB 把终端 MAC（优先 Calling-Station-Id，其次 User-Name）归一化后查
/// <see cref="AlphaId.EntityFramework.RadiusDbContext.RadiusDevices"/> 的 <see cref="RadiusDevice.SubjectId"/>。
/// 该服务是 scoped 生命周期。
/// </remarks>
public sealed class EfRadiusSubjectResolver(
    RadiusDbContext dbContext,
    ApplicationUserManager<NaturalPerson> userManager) : IRadiusSubjectResolver
{
    /// <inheritdoc />
    public async Task<string?> ResolveAsync(
        RadiusAuthenticationMethod authMethod,
        string? userName,
        string? callingStationId,
        CancellationToken cancellationToken = default)
    {
        if (authMethod == RadiusAuthenticationMethod.Mab)
        {
            string? mac = null;
            if (MacAuthenticator.TryNormalizeMac(callingStationId, out string normalizedStation))
                mac = normalizedStation;
            else if (MacAuthenticator.TryNormalizeMac(userName, out string normalizedUserName))
                mac = normalizedUserName;

            if (mac == null)
                return null;

            return await dbContext.RadiusDevices
                .AsNoTracking()
                .Where(d => d.MacAddress == mac)
                .Select(d => d.SubjectId)
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);
        }

        if (string.IsNullOrWhiteSpace(userName))
            return null;

        NaturalPerson? user = await userManager.FindByNameAsync(userName).ConfigureAwait(false);
        return user?.Id;
    }
}
