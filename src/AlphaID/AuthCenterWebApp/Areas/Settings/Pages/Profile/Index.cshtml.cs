using AlphaIdPlatform.Identity;
using AspNetWebLib;
using IdSubjects;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Extensions.Options;
using System.ComponentModel.DataAnnotations;
using System.Diagnostics;
using System.Globalization;

namespace AuthCenterWebApp.Areas.Settings.Pages.Profile;

public class IndexModel(ApplicationUserManager<NaturalPerson> personManager, SignInManager<NaturalPerson> signInManager, NaturalPersonService naturalPersonService, IOptions<RequestLocalizationOptions> localizationOptions) : PageModel
{
    [BindProperty]
    public InputModel Input { get; set; } = null!;

    public NaturalPerson Person { get; set; } = null!;

    public IdentityResult? Result { get; set; }

    /// <summary>
    /// 可供选择的时区列表。
    /// </summary>
    public IReadOnlyList<UserTimeZone.TimeZoneOption> TimeZones { get; set; } = UserTimeZone.GetTimeZoneOptions();

    /// <summary>
    /// 可供选择的语言区域列表。
    /// </summary>
    public IReadOnlyList<SelectListItem> Locales =>
        localizationOptions.Value.SupportedUICultures!
            .Select(c => new SelectListItem { Value = c.Name, Text = c.NativeName })
            .ToList();

    public async Task<IActionResult> OnGetAsync()
    {
        NaturalPerson? person = await personManager.GetUserAsync(User);
        Person = person ?? throw new InvalidOperationException("无法从登录找到用户信息，请联系系统管理员。");
        Input = new InputModel
        {
            Bio = person.Bio,
            Gender = person.Gender ?? Gender.Other,
            DateOfBirth = person.DateOfBirth?.ToDateTime(TimeOnly.MinValue),
            TimeZone = person.TimeZone,
            Locale = person.Locale
        };
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        NaturalPerson? person = await personManager.GetUserAsync(User);
        Debug.Assert(person != null);
        Person = person;

        if (!ModelState.IsValid)
            return Page();

        person.Bio = Input.Bio;
        person.Gender = Input.Gender;

        Result = await naturalPersonService.UpdateAsync(person);
        if (Result is not null && Result.Succeeded && !string.IsNullOrWhiteSpace(Input.TimeZone))
        {
            // 时区变更通过专门的方法保存（会将 Windows 时区名统一转换为 IANA 名称）。
            IdentityResult tzResult = await personManager.SetTimeZone(person, Input.TimeZone);
            if (!tzResult.Succeeded)
                Result = tzResult;
        }

        if (Result is not null && Result.Succeeded)
        {
            // 语言区域变更通过专门的方法保存（空值表示使用默认语言）。
            IdentityResult localeResult = await personManager.SetLocale(person, Input.Locale);
            if (!localeResult.Succeeded)
                Result = localeResult;
        }

        return Page();
    }

    public async Task<ActionResult> OnPostUpdateProfilePictureAsync()
    {
        if (!Request.Form.Files.Any())
            return BadRequest();

        IFormFile file = Request.Form.Files[0];
        NaturalPerson? person = await personManager.GetUserAsync(User);
        if (person == null)
            return BadRequest();
        await using Stream stream = file.OpenReadStream();
        var data = new byte[stream.Length];
        var bytesToRead = await stream.ReadAsync(data);
        IdentityResult result = await personManager.SetProfilePictureAsync(person, file.ContentType, data);
        if (result.Succeeded)
        {
            await signInManager.RefreshSignInAsync(person);
            return new JsonResult(true);
        }

        return new JsonResult("Can not update profile picture.");
    }

    public async Task<IActionResult> OnPostClearProfilePictureAsync()
    {
        NaturalPerson? person = await personManager.GetUserAsync(User);
        if (person == null)
            return BadRequest();
        Result = await personManager.ClearProfilePictureAsync(person);
        if (Result.Succeeded) await signInManager.RefreshSignInAsync(person);
        return Page();
    }

    public class InputModel
    {
        [Display(Name = "Bio", Description = "Short description about yourself.")]
        [StringLength(200, ErrorMessage = "Validate_StringLength")]
        public string? Bio { get; set; }

        [Display(Name = "Gender")]
        public Gender? Gender { get; set; }

        [Display(Name = "Date of birth")]
        [DataType(DataType.Date)]
        public DateTime? DateOfBirth { get; set; }

        [Display(Name = "Time zone", Description = "Your local time zone used to display date and time.")]
        public string? TimeZone { get; set; }

        [Display(Name = "Language and region", Description = "Your preferred language and region used to display the interface.")]
        public string? Locale { get; set; }
    }
}