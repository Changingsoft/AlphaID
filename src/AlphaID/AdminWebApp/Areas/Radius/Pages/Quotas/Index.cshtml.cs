using AlphaId.Radius.Quota;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;

namespace AdminWebApp.Areas.Radius.Pages.Quotas;

public class IndexModel(RadiusDbContext context) : PageModel
{
    public const int PageSize = 20;

    public IReadOnlyList<PolicyItem> Policies { get; set; } = [];

    /// <summary>
    /// 从编辑页重定向回来时携带的一次性提示（例如「配额策略已保存」）。
    /// </summary>
    [TempData]
    public string? ResultMessage { get; set; }

    public int TotalCount { get; set; }

    public int CurrentPage { get; set; } = 1;

    public int TotalPages => (int)Math.Ceiling(TotalCount / (double)PageSize);

    [BindProperty(SupportsGet = true)]
    [Display(Name = "Subject")]
    [StringLength(64, ErrorMessage = "Validate_StringLength")]
    public string? SubjectId { get; set; }

    [BindProperty(SupportsGet = true)]
    public int PageNumber { get; set; } = 1;

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        IQueryable<RadiusQuotaPolicy> query = context.RadiusQuotaPolicies.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(SubjectId))
            query = query.Where(p => p.SubjectId.Contains(SubjectId));

        TotalCount = await query.CountAsync(cancellationToken);

        CurrentPage = Math.Max(1, PageNumber);
        int skip = (CurrentPage - 1) * PageSize;

        Policies = await query
            .OrderByDescending(p => p.WhenChanged)
            .Skip(skip)
            .Take(PageSize)
            .Select(p => new PolicyItem
            {
                Id = p.Id,
                SubjectId = p.SubjectId,
                Enabled = p.Enabled,
                UplinkQuotaBytes = p.UplinkQuotaBytes,
                DownlinkQuotaBytes = p.DownlinkQuotaBytes,
                Action = p.Action,
                MaxConcurrentTerminals = p.MaxConcurrentTerminals,
                WhenChanged = p.WhenChanged,
            })
            .ToListAsync(cancellationToken);
    }

    public class PolicyItem
    {
        public long Id { get; set; }

        public string SubjectId { get; set; } = null!;

        public bool Enabled { get; set; }

        public long? UplinkQuotaBytes { get; set; }

        public long? DownlinkQuotaBytes { get; set; }

        public QuotaAction Action { get; set; }

        public int? MaxConcurrentTerminals { get; set; }

        public DateTimeOffset WhenChanged { get; set; }
    }
}
