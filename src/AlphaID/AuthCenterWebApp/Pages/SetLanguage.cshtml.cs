using AlphaIdPlatform.Identity;
using IdSubjects;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace AuthCenterWebApp.Pages;

[AllowAnonymous]
public class SetLanguageModel(ApplicationUserManager<NaturalPerson> personManager) : PageModel
{
    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync(string culture, string returnUrl)
    {
        Response.Cookies.Append(CookieRequestCultureProvider.DefaultCookieName,
            CookieRequestCultureProvider.MakeCookieValue(new RequestCulture(culture)),
            new CookieOptions { Expires = DateTimeOffset.UtcNow.AddYears(1) });

        // 若用户已登录，则将语言偏好持久化到账户（locale claim），
        // 使语言选择在跨设备、重新登录后保持一致。
        if (User.Identity?.IsAuthenticated == true)
        {
            NaturalPerson? person = await personManager.GetUserAsync(User);
            if (person != null)
                await personManager.SetLocale(person, culture);
        }

        return Redirect(returnUrl);
    }
}