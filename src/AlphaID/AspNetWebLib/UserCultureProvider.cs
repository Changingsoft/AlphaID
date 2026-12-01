using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Localization;
using System.Security.Claims;

namespace AspNetWebLib;

/// <summary>
/// 从当前登录用户的 <c>locale</c> 声明读取语言区域偏好，作为请求区域提供器。
/// 使界面语言能随用户账户中保存的语言偏好自动切换，跨设备、重新登录保持一致。
/// </summary>
/// <remarks>
/// 该提供器应在 Cookie 提供器之后注册，使“用户手动切换语言”的 Cookie 偏好优先，
/// 而账户中保存的 <c>locale</c> 作为登录后的默认回退。
/// </remarks>
public class UserCultureProvider : IRequestCultureProvider
{
    /// <summary>
    /// 承载用户语言区域偏好的声明类型。与 Duende.IdentityModel 的 <c>JwtClaimTypes.Locale</c> 一致。
    /// </summary>
    public const string LocaleClaimType = "locale";

    /// <inheritdoc />
    public Task<ProviderCultureResult?> DetermineProviderCultureResult(HttpContext httpContext)
    {
        ClaimsPrincipal? user = httpContext.User;
        string? locale = user?.FindFirstValue(LocaleClaimType);
        if (string.IsNullOrWhiteSpace(locale))
            return Task.FromResult<ProviderCultureResult?>(null);

        return Task.FromResult<ProviderCultureResult?>(new ProviderCultureResult(locale));
    }
}
