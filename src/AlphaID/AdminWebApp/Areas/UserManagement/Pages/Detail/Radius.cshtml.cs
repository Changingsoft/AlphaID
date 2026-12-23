using AlphaId.Radius.Accounting;
using AlphaId.Radius.Quota;
using AlphaIdPlatform.Identity;
using IdSubjects;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using System.ComponentModel.DataAnnotations;
using System.Net;

namespace AdminWebApp.Areas.UserManagement.Pages.Detail;

/// <summary>
/// 用户详情 - RADIUS 计费：展示该用户本期用量、在线终端与执行日志，并维护其配额策略。
/// </summary>
public class RadiusModel(
    ApplicationUserManager<NaturalPerson> userManager,
    RadiusDbContext radiusDbContext,
    IStringLocalizer<SharedResource> localizer) : PageModel
{
    public NaturalPerson Person { get; private set; } = null!;

    [BindProperty(SupportsGet = true)]
    public string Anchor { get; set; } = null!;

    [BindProperty]
    public InputModel Input { get; set; } = null!;

    /// <summary>该用户是否已有配额策略。</summary>
    public bool HasPolicy { get; private set; }

    /// <summary>当前计费周期键（yyyyMM）。</summary>
    public string PeriodKey { get; private set; } = string.Empty;

    public UsageSummary Usage { get; private set; } = new();

    public IReadOnlyList<SessionItem> OnlineSessions { get; private set; } = [];

    public IReadOnlyList<EnforcementItem> RecentEnforcements { get; private set; } = [];

    [TempData]
    public string? ResultMessage { get; set; }

    public async Task<IActionResult> OnGetAsync(string anchor, CancellationToken cancellationToken)
    {
        NaturalPerson? person = await userManager.FindByIdAsync(anchor);
        if (person == null)
            return NotFound();

        Anchor = anchor;
        Person = person;
        await LoadViewDataAsync(person.Id, cancellationToken);

        RadiusQuotaPolicy? policy = await radiusDbContext.RadiusQuotaPolicies
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.SubjectId == person.Id, cancellationToken);
        HasPolicy = policy != null;
        Input = policy == null
            ? new InputModel()
            : new InputModel
            {
                Enabled = policy.Enabled,
                UplinkQuotaBytes = policy.UplinkQuotaBytes,
                DownlinkQuotaBytes = policy.DownlinkQuotaBytes,
                Action = policy.Action,
                MaxConcurrentTerminals = policy.MaxConcurrentTerminals,
                ThrottleFilterId = policy.ThrottleFilterId,
                PortalFilterId = policy.PortalFilterId,
                PortalVlanId = policy.PortalVlanId,
                PortalUrl = policy.PortalUrl,
                Remark = policy.Remark,
            };
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(string anchor, CancellationToken cancellationToken)
    {
        NaturalPerson? person = await userManager.FindByIdAsync(anchor);
        if (person == null)
            return NotFound();

        Anchor = anchor;
        Person = person;

        if (!ModelState.IsValid)
        {
            await LoadViewDataAsync(person.Id, cancellationToken);
            HasPolicy = await radiusDbContext.RadiusQuotaPolicies.AnyAsync(p => p.SubjectId == person.Id, cancellationToken);
            return Page();
        }

        RadiusQuotaPolicy? policy = await radiusDbContext.RadiusQuotaPolicies
            .FirstOrDefaultAsync(p => p.SubjectId == person.Id, cancellationToken);
        if (policy == null)
        {
            policy = new RadiusQuotaPolicy(person.Id);
            radiusDbContext.RadiusQuotaPolicies.Add(policy);
        }

        policy.Enabled = Input.Enabled;
        policy.UplinkQuotaBytes = Input.UplinkQuotaBytes;
        policy.DownlinkQuotaBytes = Input.DownlinkQuotaBytes;
        policy.Action = Input.Action;
        policy.MaxConcurrentTerminals = Input.MaxConcurrentTerminals;
        policy.ThrottleFilterId = NullIfWhiteSpace(Input.ThrottleFilterId);
        policy.PortalFilterId = NullIfWhiteSpace(Input.PortalFilterId);
        policy.PortalVlanId = Input.PortalVlanId;
        policy.PortalUrl = NullIfWhiteSpace(Input.PortalUrl);
        policy.Remark = NullIfWhiteSpace(Input.Remark);
        policy.WhenChanged = DateTimeOffset.UtcNow;

        await radiusDbContext.SaveChangesAsync(cancellationToken);

        ResultMessage = localizer["Quota policy saved."];
        return RedirectToPage("Radius", new { anchor });
    }

    public async Task<IActionResult> OnPostRemoveAsync(string anchor, CancellationToken cancellationToken)
    {
        NaturalPerson? person = await userManager.FindByIdAsync(anchor);
        if (person == null)
            return NotFound();

        RadiusQuotaPolicy? policy = await radiusDbContext.RadiusQuotaPolicies
            .FirstOrDefaultAsync(p => p.SubjectId == person.Id, cancellationToken);
        if (policy != null)
        {
            radiusDbContext.RadiusQuotaPolicies.Remove(policy);
            await radiusDbContext.SaveChangesAsync(cancellationToken);
        }

        ResultMessage = localizer["Quota policy removed."];
        return RedirectToPage("Radius", new { anchor });
    }

    private async Task LoadViewDataAsync(string subjectId, CancellationToken cancellationToken)
    {
        TimeZoneInfo timeZone = BillingPeriod.ResolveTimeZone(null);
        PeriodKey = BillingPeriod.GetPeriodKey(DateTimeOffset.UtcNow, timeZone);

        IQueryable<RadiusSession> periodQuery = radiusDbContext.RadiusSessions
            .AsNoTracking()
            .Where(s => s.SubjectId == subjectId && s.PeriodKey == PeriodKey);

        Usage = new UsageSummary
        {
            UplinkOctets = await periodQuery.SumAsync(s => s.InputOctets, cancellationToken),
            DownlinkOctets = await periodQuery.SumAsync(s => s.OutputOctets, cancellationToken),
            SessionCount = await periodQuery.CountAsync(cancellationToken),
            OnlineCount = await periodQuery.CountAsync(s => s.Status == RadiusSessionStatus.Online, cancellationToken),
            TotalSeconds = await periodQuery.SumAsync(s => s.SessionTime, cancellationToken),
        };

        OnlineSessions = await radiusDbContext.RadiusSessions
            .AsNoTracking()
            .Where(s => s.SubjectId == subjectId && s.Status == RadiusSessionStatus.Online)
            .OrderByDescending(s => s.LastSeenAt)
            .Select(s => new SessionItem
            {
                Id = s.Id,
                UserName = s.UserName,
                CallingStationId = s.CallingStationId,
                FramedIpAddress = s.FramedIpAddress,
                NasIpAddress = s.NasIpAddress,
                AcctSessionId = s.AcctSessionId,
                StartedAt = s.StartedAt,
                LastSeenAt = s.LastSeenAt,
                InputOctets = s.InputOctets,
                OutputOctets = s.OutputOctets,
            })
            .ToListAsync(cancellationToken);

        RecentEnforcements = await radiusDbContext.RadiusEnforcementLogs
            .AsNoTracking()
            .Where(l => l.SubjectId == subjectId)
            .OrderByDescending(l => l.WhenRecorded)
            .Take(10)
            .Select(l => new EnforcementItem
            {
                WhenRecorded = l.WhenRecorded,
                Kind = l.Kind,
                Succeeded = l.Succeeded,
                AcctSessionId = l.AcctSessionId,
                FailureReason = l.FailureReason,
            })
            .ToListAsync(cancellationToken);
    }

    private static string? NullIfWhiteSpace(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    public class UsageSummary
    {
        public long UplinkOctets { get; set; }

        public long DownlinkOctets { get; set; }

        public int SessionCount { get; set; }

        public int OnlineCount { get; set; }

        public long TotalSeconds { get; set; }
    }

    public class SessionItem
    {
        public long Id { get; set; }

        public string? UserName { get; set; }

        public string? CallingStationId { get; set; }

        public IPAddress? FramedIpAddress { get; set; }

        public IPAddress? NasIpAddress { get; set; }

        public string? AcctSessionId { get; set; }

        public DateTimeOffset StartedAt { get; set; }

        public DateTimeOffset LastSeenAt { get; set; }

        public long InputOctets { get; set; }

        public long OutputOctets { get; set; }
    }

    public class EnforcementItem
    {
        public DateTime WhenRecorded { get; set; }

        /// <summary>展示用时的时间（标记为 UTC，交由 DateTimeOffset 显示模板换算到用户时区）。</summary>
        public DateTimeOffset WhenRecordedUtc => new(DateTime.SpecifyKind(WhenRecorded, DateTimeKind.Utc));

        public RadiusEnforcementKind Kind { get; set; }

        public bool Succeeded { get; set; }

        public string? AcctSessionId { get; set; }

        public string? FailureReason { get; set; }
    }

    public class InputModel
    {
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

        [Display(Name = "Max concurrent terminals")]
        [Range(1, int.MaxValue, ErrorMessage = "Validate_Range")]
        public int? MaxConcurrentTerminals { get; set; }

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

        [Display(Name = "Remark")]
        [StringLength(200, ErrorMessage = "Validate_StringLength")]
        public string? Remark { get; set; }
    }
}
