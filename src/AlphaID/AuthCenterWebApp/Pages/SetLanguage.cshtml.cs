using AlphaIdPlatform.Identity;
using IdSubjects;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace AuthCenterWebApp.Pages;

[AllowAnonymous]
public class SetLanguageModel(ApplicationUserManager<NaturalPerson> personManager, SignInManager<NaturalPerson> signInManager) : PageModel
{
    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync(string culture, string returnUrl)
    {
        // culture 为空表示用户选择了“默认”：清除界面上的语言选择（Cookie），
        // 让后续的提供器（账户 locale → 浏览器语言 → 配置默认）依次接管。
        if (string.IsNullOrWhiteSpace(culture))
        {
            Response.Cookies.Delete(CookieRequestCultureProvider.DefaultCookieName);
        }
        else
        {
            Response.Cookies.Append(CookieRequestCultureProvider.DefaultCookieName,
                CookieRequestCultureProvider.MakeCookieValue(new RequestCulture(culture)),
                new CookieOptions { Expires = DateTimeOffset.UtcNow.AddYears(1) });
        }

        // 若用户已登录，则将语言偏好持久化到账户（locale claim），
        // 使语言选择在跨设备、重新登录后保持一致；选择“默认”时清除账户偏好，
        // 以便回退到浏览器语言或配置默认语言。
        if (User.Identity?.IsAuthenticated == true)
        {
            NaturalPerson? person = await personManager.GetUserAsync(User);
            if (person != null)
            {
                await personManager.SetLocale(person, string.IsNullOrWhiteSpace(culture) ? null : culture);
                // 刷新登录，使认证 Cookie 中缓存的 locale claim 与账户同步，
                // 否则选择“默认”后当前会话仍会沿用旧的 locale claim 直到重新登录。
                await signInManager.RefreshSignInAsync(person);
            }
        }

        return Redirect(returnUrl);
    }
}