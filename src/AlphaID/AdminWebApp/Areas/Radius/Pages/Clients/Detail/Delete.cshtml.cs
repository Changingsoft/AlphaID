using Microsoft.AspNetCore.Mvc;

namespace AdminWebApp.Areas.Radius.Pages.Clients.Detail;

public class DeleteModel(RadiusDbContext context) : PageModel
{
    public RadiusClient Data { get; set; } = null!;

    public async Task<IActionResult> OnGetAsync(int anchor, CancellationToken cancellationToken)
    {
        RadiusClient? client = await context.RadiusClients.FindAsync([anchor], cancellationToken);
        if (client == null)
            return NotFound();

        Data = client;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(int anchor, CancellationToken cancellationToken)
    {
        RadiusClient? client = await context.RadiusClients.FindAsync([anchor], cancellationToken);
        if (client == null)
            return NotFound();

        context.RadiusClients.Remove(client);
        await context.SaveChangesAsync(cancellationToken);

        return RedirectToPage("../Index");
    }
}
