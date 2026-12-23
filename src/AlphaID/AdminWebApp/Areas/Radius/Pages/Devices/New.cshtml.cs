using AlphaId.Radius.Authentication;
using AlphaIdPlatform.Identity;
using IdSubjects;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;
using System.ComponentModel.DataAnnotations;
using System.Text.RegularExpressions;

namespace AdminWebApp.Areas.Radius.Pages.Devices;

public partial class NewModel(
    RadiusDbContext context,
    IStringLocalizer<SharedResource> localizer,
    ApplicationUserManager<NaturalPerson> userManager) : PageModel
{
    [BindProperty]
    public InputModel Input { get; set; } = null!;

    public void OnGet()
    {
        // 显式给表单一个实例：Input 为 null 时 asp-for 取不到模型值，
        // 输入框的初值与 TagHelper 行为都会退化成不可预期的状态。
        Input = new InputModel();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (!MacRegex().IsMatch(Input.MacAddress))
            ModelState.AddModelError(nameof(Input.MacAddress), localizer["Validate_MacAddress"]);

        string? subjectId = string.IsNullOrWhiteSpace(Input.SubjectId) ? null : Input.SubjectId.Trim();
        if (subjectId != null && await userManager.FindByIdAsync(subjectId) == null)
            ModelState.AddModelError(nameof(Input.SubjectId), localizer["Validate_SubjectNotExists"]);

        if (!ModelState.IsValid)
            return Page();

        string normalized = MacAuthenticator.NormalizeMac(Input.MacAddress);

        bool exists = context.RadiusDevices.Any(d => d.MacAddress == normalized);
        if (exists)
        {
            ModelState.AddModelError(nameof(Input.MacAddress), localizer["Validate_MacAddressExists"]);
            return Page();
        }

        // 新建设备默认即启用（RadiusDevice 构造函数已置 Enabled = true），启用与否仅能在编辑界面调整。
        var device = new RadiusDevice(Input.MacAddress, Input.Name)
        {
            Owner = Input.Owner,
            SubjectId = subjectId,
            Remark = Input.Remark,
        };

        context.RadiusDevices.Add(device);
        await context.SaveChangesAsync(cancellationToken);

        return RedirectToPage("Index");
    }

    [GeneratedRegex(@"^[0-9A-Fa-f]{2}([:-]?)[0-9A-Fa-f]{2}(\1[0-9A-Fa-f]{2}){4}$")]
    private static partial Regex MacRegex();

    public class InputModel
    {
        [Display(Name = "MAC address", Prompt = "AA:BB:CC:DD:EE:FF")]
        [Required(ErrorMessage = "Validate_Required")]
        [StringLength(20, ErrorMessage = "Validate_StringLength")]
        public string MacAddress { get; set; } = null!;

        [Display(Name = "Name")]
        [StringLength(100, ErrorMessage = "Validate_StringLength")]
        public string? Name { get; set; }

        [Display(Name = "Owner")]
        [StringLength(100, ErrorMessage = "Validate_StringLength")]
        public string? Owner { get; set; }

        [Display(Name = "Subject")]
        [StringLength(64, ErrorMessage = "Validate_StringLength")]
        public string? SubjectId { get; set; }

        [Display(Name = "Remark")]
        [StringLength(200, ErrorMessage = "Validate_StringLength")]
        public string? Remark { get; set; }
    }
}
