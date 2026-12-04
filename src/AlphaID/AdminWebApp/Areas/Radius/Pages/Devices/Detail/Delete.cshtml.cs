using AlphaId.Radius;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace AdminWebApp.Areas.Radius.Pages.Devices.Detail;

public class DeleteModel(RadiusDbContext context) : PageModel
{
    public RadiusDevice Data { get; set; } = null!;

    public async Task<IActionResult> OnGetAsync(int anchor, CancellationToken cancellationToken)
    {
        RadiusDevice? device = await context.RadiusDevices.FindAsync([anchor], cancellationToken);
        if (device == null)
            return NotFound();

        Data = device;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(int anchor, CancellationToken cancellationToken)
    {
        RadiusDevice? device = await context.RadiusDevices.FindAsync([anchor], cancellationToken);
        if (device == null)
            return NotFound();

        context.RadiusDevices.Remove(device);
        await context.SaveChangesAsync(cancellationToken);

        return RedirectToPage("../Index");
    }
}
