using AlphaId.Radius;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Net.Sockets;

namespace AdminWebApp.Areas.Radius.Pages.Clients;

public class NewModel(RadiusDbContext context) : PageModel
{
    [BindProperty]
    public InputModel Input { get; set; } = null!;

    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (!IsValidIpOrCidr(Input.IpAddress))
            ModelState.AddModelError(nameof(Input.IpAddress), "IP address or CIDR is invalid.");

        if (!ModelState.IsValid)
            return Page();

        var client = new RadiusClient(Input.Name, Input.IpAddress, Input.SharedSecret)
        {
            Enabled = Input.Enabled,
            AllowPasswordAuthentication = Input.AllowPasswordAuthentication,
            AllowMacAuthentication = Input.AllowMacAuthentication,
            AllowedProtocols = NormalizeProtocols(Input.AllowedProtocols),
            Remark = Input.Remark,
        };

        context.RadiusClients.Add(client);
        await context.SaveChangesAsync(cancellationToken);

        return RedirectToPage("Index");
    }

    private static bool IsValidIpOrCidr(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;

        // CIDR 网段。
        if (value.Contains('/'))
        {
            string[] parts = value.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2 || !IPAddress.TryParse(parts[0], out IPAddress? network))
                return false;

            if (!int.TryParse(parts[1], out int prefixLength) || prefixLength < 0)
                return false;

            int maxPrefix = network.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
            return prefixLength <= maxPrefix;
        }

        // 单个 IP。
        return IPAddress.TryParse(value, out _);
    }

    private static string? NormalizeProtocols(string? protocols)
    {
        if (string.IsNullOrWhiteSpace(protocols))
            return null;

        string[] items = protocols
            .Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.ToUpperInvariant())
            .Distinct()
            .ToArray();

        return items.Length == 0 ? null : string.Join(',', items);
    }

    public class InputModel
    {
        [Display(Name = "Name")]
        [Required(ErrorMessage = "Validate_Required")]
        [StringLength(100, ErrorMessage = "Validate_StringLength")]
        public string Name { get; set; } = null!;

        [Display(Name = "IP address", Prompt = "192.168.1.0/24")]
        [Required(ErrorMessage = "Validate_Required")]
        [StringLength(64, ErrorMessage = "Validate_StringLength")]
        public string IpAddress { get; set; } = null!;

        [Display(Name = "Shared secret")]
        [Required(ErrorMessage = "Validate_Required")]
        [StringLength(256, MinimumLength = 6, ErrorMessage = "Validate_StringLength")]
        [DataType(DataType.Password)]
        public string SharedSecret { get; set; } = null!;

        [Display(Name = "Enabled")]
        public bool Enabled { get; set; } = true;

        [Display(Name = "Allow password authentication")]
        public bool AllowPasswordAuthentication { get; set; } = true;

        [Display(Name = "Allow MAC authentication")]
        public bool AllowMacAuthentication { get; set; }

        [Display(Name = "Allowed protocols", Prompt = "PAP,MSCHAPV2,PEAP")]
        [StringLength(200, ErrorMessage = "Validate_StringLength")]
        public string? AllowedProtocols { get; set; }

        [Display(Name = "Remark")]
        [StringLength(200, ErrorMessage = "Validate_StringLength")]
        public string? Remark { get; set; }
    }
}
