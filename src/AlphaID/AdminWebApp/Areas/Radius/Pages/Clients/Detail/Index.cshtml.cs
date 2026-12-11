using AlphaId.Radius.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;
using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Net.Sockets;

namespace AdminWebApp.Areas.Radius.Pages.Clients.Detail;

public class IndexModel(RadiusDbContext context, IStringLocalizer<SharedResource> localizer) : PageModel
{
    public RadiusClient Data { get; set; } = null!;

    [BindProperty]
    public InputModel Input { get; set; } = null!;

    public async Task<IActionResult> OnGetAsync(int anchor, CancellationToken cancellationToken)
    {
        RadiusClient? client = await context.RadiusClients.FindAsync([anchor], cancellationToken);
        if (client == null)
            return NotFound();

        Data = client;
        Input = new InputModel
        {
            Name = client.Name,
            IpAddress = client.IpAddress,
            Enabled = client.Enabled,
            AllowPap = client.AllowedAuthenticationMethods.HasFlag(RadiusAuthenticationMethodFlags.Pap),
            AllowMsChapV2 = client.AllowedAuthenticationMethods.HasFlag(RadiusAuthenticationMethodFlags.MsChapV2),
            AllowPeap = client.AllowedAuthenticationMethods.HasFlag(RadiusAuthenticationMethodFlags.Peap),
            AllowMab = client.AllowedAuthenticationMethods.HasFlag(RadiusAuthenticationMethodFlags.Mab),
            Remark = client.Remark,
        };
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(int anchor, CancellationToken cancellationToken)
    {
        RadiusClient? client = await context.RadiusClients.FindAsync([anchor], cancellationToken);
        if (client == null)
            return NotFound();

        if (!IsValidIpOrCidr(Input.IpAddress))
            ModelState.AddModelError(nameof(Input.IpAddress), localizer["Validate_IpAddressCidr"]);

        if (!ModelState.IsValid)
        {
            Data = client;
            return Page();
        }

        client.Name = Input.Name;
        client.IpAddress = Input.IpAddress;
        client.Enabled = Input.Enabled;
        client.AllowedAuthenticationMethods = BuildMethodFlags();
        client.Remark = Input.Remark;

        // 仅当填写了新密钥时才重置；留空表示保持原密钥不变。
        if (!string.IsNullOrWhiteSpace(Input.SharedSecret))
            client.SharedSecret = Input.SharedSecret;

        client.WhenChanged = DateTimeOffset.UtcNow;
        await context.SaveChangesAsync(cancellationToken);

        return RedirectToPage("Index");
    }

    private RadiusAuthenticationMethodFlags BuildMethodFlags()
    {
        var flags = RadiusAuthenticationMethodFlags.None;
        if (Input.AllowPap) flags |= RadiusAuthenticationMethodFlags.Pap;
        if (Input.AllowMsChapV2) flags |= RadiusAuthenticationMethodFlags.MsChapV2;
        if (Input.AllowPeap) flags |= RadiusAuthenticationMethodFlags.Peap;
        if (Input.AllowMab) flags |= RadiusAuthenticationMethodFlags.Mab;
        return flags;
    }

    private static bool IsValidIpOrCidr(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;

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

        return IPAddress.TryParse(value, out _);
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
        [StringLength(256, MinimumLength = 6, ErrorMessage = "Validate_StringLength")]
        [DataType(DataType.Password)]
        public string? SharedSecret { get; set; }

        [Display(Name = "Enabled")]
        public bool Enabled { get; set; }

        [Display(Name = "Allow PAP")]
        public bool AllowPap { get; set; }

        [Display(Name = "Allow MS-CHAPv2")]
        public bool AllowMsChapV2 { get; set; }

        [Display(Name = "Allow PEAP")]
        public bool AllowPeap { get; set; }

        [Display(Name = "Allow MAB")]
        public bool AllowMab { get; set; }

        [Display(Name = "Remark")]
        [StringLength(200, ErrorMessage = "Validate_StringLength")]
        public string? Remark { get; set; }
    }
}
