using AlphaId.Radius.Authentication;
using AlphaId.Radius.Quota;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;
using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Net.Sockets;

namespace AdminWebApp.Areas.Radius.Pages.Clients;

public class NewModel(RadiusDbContext context, IStringLocalizer<SharedResource> localizer) : PageModel
{
    [BindProperty]
    public InputModel Input { get; set; } = null!;

    public void OnGet()
    {
        // 表单初值必须与实体新建时的默认值（RadiusClient.DefaultAuthenticationMethods）一致。
        // Input 若留空，asp-for 取不到模型值，四个复选框会渲染成全部未勾选，
        // 用户直接提交就会把默认允许的 PAP / MS-CHAPv2 / PEAP 全部清掉。
        Input = new InputModel
        {
            AllowPap = RadiusClient.DefaultAuthenticationMethods.HasFlag(RadiusAuthenticationMethodFlags.Pap),
            AllowMsChapV2 = RadiusClient.DefaultAuthenticationMethods.HasFlag(RadiusAuthenticationMethodFlags.MsChapV2),
            AllowPeap = RadiusClient.DefaultAuthenticationMethods.HasFlag(RadiusAuthenticationMethodFlags.Peap),
            AllowMab = RadiusClient.DefaultAuthenticationMethods.HasFlag(RadiusAuthenticationMethodFlags.Mab),
        };
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (!IsValidIpOrCidr(Input.IpAddress))
            ModelState.AddModelError(nameof(Input.IpAddress), localizer["Validate_IpAddressCidr"]);

        if (!ModelState.IsValid)
            return Page();

        // 新建客户端默认即启用（RadiusClient 构造函数已置 Enabled = true），启用与否仅能在编辑界面调整。
        var client = new RadiusClient(Input.Name, Input.IpAddress, Input.SharedSecret)
        {
            AllowedAuthenticationMethods = BuildMethodFlags(),
            ThrottleMode = Input.ThrottleMode,
            PortalMode = Input.PortalMode,
            SupportsCoA = Input.SupportsCoA,
            CoAPort = Input.CoAPort,
            CoASharedSecret = string.IsNullOrWhiteSpace(Input.CoASharedSecret) ? null : Input.CoASharedSecret,
            Remark = Input.Remark,
        };

        context.RadiusClients.Add(client);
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

        [Display(Name = "Allow PAP")]
        public bool AllowPap { get; set; } = true;

        [Display(Name = "Allow MS-CHAPv2")]
        public bool AllowMsChapV2 { get; set; } = true;

        [Display(Name = "Allow PEAP")]
        public bool AllowPeap { get; set; } = true;

        [Display(Name = "Allow MAB")]
        public bool AllowMab { get; set; }

        [Display(Name = "Throttle mode")]
        public ThrottleMode ThrottleMode { get; set; }

        [Display(Name = "Portal mode")]
        public PortalMode PortalMode { get; set; }

        [Display(Name = "CoA support")]
        public bool SupportsCoA { get; set; }

        [Display(Name = "CoA port")]
        [Range(1, 65535, ErrorMessage = "Validate_Range")]
        public int CoAPort { get; set; } = 3799;

        [Display(Name = "CoA shared secret")]
        [StringLength(256, ErrorMessage = "Validate_StringLength")]
        [DataType(DataType.Password)]
        public string? CoASharedSecret { get; set; }

        [Display(Name = "Remark")]
        [StringLength(200, ErrorMessage = "Validate_StringLength")]
        public string? Remark { get; set; }
    }
}
