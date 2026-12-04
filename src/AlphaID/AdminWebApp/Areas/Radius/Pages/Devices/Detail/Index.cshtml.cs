using AlphaId.Radius;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using System.ComponentModel.DataAnnotations;

namespace AdminWebApp.Areas.Radius.Pages.Devices.Detail;

public class IndexModel(RadiusDbContext context) : PageModel
{
    public RadiusDevice Data { get; set; } = null!;

    [BindProperty]
    public InputModel Input { get; set; } = null!;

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

        if (!ModelState.IsValid)
        {
            Data = device;
            return Page();
        }

        device.Name = Input.Name;
        device.Owner = Input.Owner;
        device.Remark = Input.Remark;
        device.Enabled = Input.Enabled;
        device.WhenChanged = DateTimeOffset.UtcNow;

        await context.SaveChangesAsync(cancellationToken);

        return RedirectToPage("Index");
    }

    public class InputModel
    {
        [Display(Name = "Name")]
        [StringLength(100, ErrorMessage = "Validate_StringLength")]
        public string? Name { get; set; }

        [Display(Name = "Owner")]
        [StringLength(100, ErrorMessage = "Validate_StringLength")]
        public string? Owner { get; set; }

        [Display(Name = "Remark")]
        [StringLength(200, ErrorMessage = "Validate_StringLength")]
        public string? Remark { get; set; }

        [Display(Name = "Enabled")]
        public bool Enabled { get; set; }
    }
}
