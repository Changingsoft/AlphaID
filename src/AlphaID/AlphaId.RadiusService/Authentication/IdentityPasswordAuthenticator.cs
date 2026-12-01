using AlphaId.Radius.Authentication;
using AlphaIdPlatform.Identity;
using IdSubjects;
using Microsoft.Extensions.Logging;

namespace AlphaId.RadiusService.Authentication;

/// <summary>
/// 基于 Alpha ID 身份库的账号密码验证服务。
/// 通过 <see cref="ApplicationUserManager{NaturalPerson}"/> 校验用户名与密码，并读取 NT 哈希用于 MS-CHAPv2。
/// </summary>
public class IdentityPasswordAuthenticator(
    ApplicationUserManager<NaturalPerson> userManager,
    ILogger<IdentityPasswordAuthenticator> logger) : IPasswordAuthenticator
{
    public async Task<PasswordVerificationResult> VerifyAsync(string userName, string password, CancellationToken cancellationToken = default)
    {
        NaturalPerson? user = await userManager.FindByNameAsync(userName);
        if (user == null)
        {
            logger.LogWarning("RADIUS 认证失败：用户 {UserName} 不存在", userName);
            return PasswordVerificationResult.Failed("用户不存在");
        }

        // 禁用用户直接拒绝，并记录失败（与登录逻辑一致）。
        if (!user.Enabled)
        {
            await userManager.AccessFailedAsync(user);
            logger.LogWarning("RADIUS 认证失败：用户 {UserName} 已禁用", userName);
            return PasswordVerificationResult.Failed("用户已禁用");
        }

        bool verified = await userManager.CheckPasswordAsync(user, password);
        if (!verified)
        {
            await userManager.AccessFailedAsync(user);
            logger.LogWarning("RADIUS 认证失败：用户 {UserName} 密码错误", userName);
            return PasswordVerificationResult.Failed("密码错误");
        }

        await userManager.AccessSuccededAsync(user, "radius");
        logger.LogInformation("RADIUS 认证成功：用户 {UserName}", userName);
        return PasswordVerificationResult.Succeeded;
    }

    public async Task<string?> GetNtHashAsync(string userName, CancellationToken cancellationToken = default)
    {
        NaturalPerson? user = await userManager.FindByNameAsync(userName);
        return user?.NtHash;
    }
}
