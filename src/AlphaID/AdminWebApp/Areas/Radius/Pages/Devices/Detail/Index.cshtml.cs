using AlphaIdPlatform.Identity;
using IdSubjects;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;
using System.ComponentModel.DataAnnotations;

namespace AdminWebApp.Areas.Radius.Pages.Devices.Detail;

public class IndexModel(
    RadiusDbContext context,
    IStringLocalizer<SharedResource> localizer,
    ApplicationUserManager<NaturalPerson> userManager) : PageModel
{
    public RadiusDevice Data { get; set; } = null!;

    [BindProperty]
    public InputModel Input { get; set; } = null!;

    /// <summary>
    /// 保存成功后带回列表页显示的一次性提示。
    /// </summary>
    [TempData]
    public string? ResultMessage { get; set; }

    public async Task<IActionResult> OnGetAsync(int anchor, CancellationToken cancellationToken)
    {
        RadiusDevice? device = await context.RadiusDevices.FindAsync([anchor], cancellationToken);
        if (device == null)
            return NotFound();

        Data = device;
        Input = new InputModel
        {
            Name = device.Name,
            Owner = device.Owner,
            SubjectId = device.SubjectId,
            Remark = device.Remark,
            Enabled = device.Enabled,
        };
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(int anchor, CancellationToken cancellationToken)
    {
        RadiusDevice? device = await context.RadiusDevices.FindAsync([anchor], cancellationToken);
        if (device == null)
            return NotFound();

        string? subjectId = string.IsNullOrWhiteSpace(Input.SubjectId) ? null : Input.SubjectId.Trim();
        if (subjectId != null && await userManager.FindByIdAsync(subjectId) == null)
            ModelState.AddModelError(nameof(Input.SubjectId), localizer["Validate_SubjectNotExists"]);

        if (!ModelState.IsValid)
        {
            Data = device;
            return Page();
        }

        device.Name = Input.Name;
        device.Owner = Input.Owner;
        device.SubjectId = subjectId;
        device.Remark = Input.Remark;
        device.Enabled = Input.Enabled;
        device.WhenChanged = DateTimeOffset.UtcNow;

        await context.SaveChangesAsync(cancellationToken);

        ResultMessage = localizer["Device saved."];
        // 同客户端编辑页：RedirectToPage("Index") 会解析成 Detail/Index，等于原地刷新。
        return RedirectToPage("../Index");
    }

    public class InputModel
    {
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

        [Display(Name = "Enabled")]
        public bool Enabled { get; set; }
    }
}
