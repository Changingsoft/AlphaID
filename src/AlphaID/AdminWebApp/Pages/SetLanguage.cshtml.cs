using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.Mvc;

namespace AdminWebApp.Pages;

[AllowAnonymous]
public class SetLanguageModel : PageModel
{
    public void OnGet()
    {
    }

    public IActionResult OnPost(string culture, string returnUrl)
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

        return Redirect(returnUrl);
    }
}