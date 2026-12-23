using AlphaId.Radius.Quota;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using System.ComponentModel.DataAnnotations;

namespace AdminWebApp.Areas.Radius.Pages.Quotas;

public class EditModel(RadiusDbContext context, IStringLocalizer<SharedResource> localizer) : PageModel
{
    public bool IsNew { get; private set; }

    public RadiusQuotaPolicy? Data { get; private set; }

    [BindProperty]
    public InputModel Input { get; set; } = null!;

    [TempData]
    public string? ResultMessage { get; set; }

    public async Task<IActionResult> OnGetAsync(long? anchor, CancellationToken cancellationToken)
    {
        if (anchor.HasValue)
        {
            RadiusQuotaPolicy? policy = await context.RadiusQuotaPolicies.FindAsync([anchor.Value], cancellationToken);
            if (policy == null)
                return NotFound();

            Data = policy;
            IsNew = false;
            Input = new InputModel
            {
                SubjectId = policy.SubjectId,
                Enabled = policy.Enabled,
                UplinkQuotaBytes = policy.UplinkQuotaBytes,
                DownlinkQuotaBytes = policy.DownlinkQuotaBytes,
                Action = policy.Action,
                ThrottleFilterId = policy.ThrottleFilterId,
                PortalFilterId = policy.PortalFilterId,
                PortalVlanId = policy.PortalVlanId,
                PortalUrl = policy.PortalUrl,
                MaxConcurrentTerminals = policy.MaxConcurrentTerminals,
                Remark = policy.Remark,
            };
        }
        else
        {
            IsNew = true;
            Input = new InputModel();
        }

        return Page();
    }

    public async Task<IActionResult> OnPostAsync(long? anchor, CancellationToken cancellationToken)
    {
        RadiusQuotaPolicy? policy = null;
        if (anchor.HasValue)
        {
            policy = await context.RadiusQuotaPolicies.FindAsync([anchor.Value], cancellationToken);
            if (policy == null)
                return NotFound();
        }

        IsNew = policy == null;
        Data = policy;

        string subjectId = Input.SubjectId?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(subjectId))
        {
            ModelState.AddModelError("Input.SubjectId", localizer["Validate_Required"]);
            return Page();
        }

        if (!ModelState.IsValid)
            return Page();

        bool duplicate = await context.RadiusQuotaPolicies.AnyAsync(
            p => p.SubjectId == subjectId && (policy == null || p.Id != policy.Id), cancellationToken);
        if (duplicate)
        {
            ModelState.AddModelError("Input.SubjectId", localizer["Validate_SubjectQuotaPolicyExists"]);
            return Page();
        }

        if (policy == null)
        {
            policy = new RadiusQuotaPolicy(subjectId);
            context.RadiusQuotaPolicies.Add(policy);
        }

        policy.SubjectId = subjectId;
        policy.Enabled = Input.Enabled;
        policy.UplinkQuotaBytes = Input.UplinkQuotaBytes;
        policy.DownlinkQuotaBytes = Input.DownlinkQuotaBytes;
        policy.Action = Input.Action;
        policy.ThrottleFilterId = NullIfWhiteSpace(Input.ThrottleFilterId);
        policy.PortalFilterId = NullIfWhiteSpace(Input.PortalFilterId);
        policy.PortalVlanId = Input.PortalVlanId;
        policy.PortalUrl = NullIfWhiteSpace(Input.PortalUrl);
        policy.MaxConcurrentTerminals = Input.MaxConcurrentTerminals;
        policy.Remark = NullIfWhiteSpace(Input.Remark);
        policy.WhenChanged = DateTimeOffset.UtcNow;

        await context.SaveChangesAsync(cancellationToken);

        ResultMessage = localizer["Quota policy saved."];
        return RedirectToPage("Index");
    }

    private static string? NullIfWhiteSpace(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    public class InputModel
    {
        [Display(Name = "Subject")]
        [Required(ErrorMessage = "Validate_Required")]
        [StringLength(64, ErrorMessage = "Validate_StringLength")]
        public string SubjectId { get; set; } = null!;

        [Display(Name = "Enabled")]
        public bool Enabled { get; set; } = true;

        [Display(Name = "Uplink quota (bytes)")]
        [Range(0, long.MaxValue, ErrorMessage = "Validate_Range")]
        public long? UplinkQuotaBytes { get; set; }

        [Display(Name = "Downlink quota (bytes)")]
        [Range(0, long.MaxValue, ErrorMessage = "Validate_Range")]
        public long? DownlinkQuotaBytes { get; set; }

        [Display(Name = "Action")]
        public QuotaAction Action { get; set; } = QuotaAction.Reject;

        [Display(Name = "Throttle Filter-Id")]
        [StringLength(128, ErrorMessage = "Validate_StringLength")]
        public string? ThrottleFilterId { get; set; }

        [Display(Name = "Portal Filter-Id")]
        [StringLength(128, ErrorMessage = "Validate_StringLength")]
        public string? PortalFilterId { get; set; }

        [Display(Name = "Portal VLAN ID")]
        [Range(1, 4094, ErrorMessage = "Validate_Range")]
        public int? PortalVlanId { get; set; }

        [Display(Name = "Portal URL")]
        [StringLength(512, ErrorMessage = "Validate_StringLength")]
        public string? PortalUrl { get; set; }

        [Display(Name = "Max concurrent terminals")]
        [Range(1, int.MaxValue, ErrorMessage = "Validate_Range")]
        public int? MaxConcurrentTerminals { get; set; }

        [Display(Name = "Remark")]
        [StringLength(200, ErrorMessage = "Validate_StringLength")]
        public string? Remark { get; set; }
    }
}
