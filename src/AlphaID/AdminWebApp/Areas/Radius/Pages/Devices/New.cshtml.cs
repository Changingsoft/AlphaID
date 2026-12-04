using AlphaId.Radius;
using AlphaId.Radius.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using System.ComponentModel.DataAnnotations;
using System.Text.RegularExpressions;

namespace AdminWebApp.Areas.Radius.Pages.Devices;

public partial class NewModel(RadiusDbContext context) : PageModel
{
    [BindProperty]
    public InputModel Input { get; set; } = null!;

    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (!MacRegex().IsMatch(Input.MacAddress))
            ModelState.AddModelError(nameof(Input.MacAddress), "MAC address is invalid.");

        if (!ModelState.IsValid)
            return Page();

        string normalized = MacAuthenticator.NormalizeMac(Input.MacAddress);

        bool exists = context.RadiusDevices.Any(d => d.MacAddress == normalized);
        if (exists)
        {
            ModelState.AddModelError(nameof(Input.MacAddress), "A device with this MAC address already exists.");
            return Page();
        }

        var device = new RadiusDevice(Input.MacAddress, Input.Name)
        {
            Enabled = Input.Enabled,
            Owner = Input.Owner,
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

        [Display(Name = "Remark")]
        [StringLength(200, ErrorMessage = "Validate_StringLength")]
        public string? Remark { get; set; }

        [Display(Name = "Enabled")]
        public bool Enabled { get; set; } = true;
    }
}
