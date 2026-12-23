using AlphaId.Radius.Quota;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
using System.Net;

namespace AdminWebApp.Areas.Radius.Pages.Enforcement;

public class IndexModel(RadiusDbContext context) : PageModel
{
    public const int PageSize = 30;

    public IReadOnlyList<EnforcementItem> Logs { get; set; } = [];

    public int TotalCount { get; set; }

    public int CurrentPage { get; set; } = 1;

    public int TotalPages => (int)Math.Ceiling(TotalCount / (double)PageSize);

    [BindProperty(SupportsGet = true)]
    [Display(Name = "Subject")]
    [StringLength(64, ErrorMessage = "Validate_StringLength")]
    public string? SubjectId { get; set; }

    [BindProperty(SupportsGet = true)]
    [Display(Name = "Kind")]
    public RadiusEnforcementKind? Kind { get; set; }

    [BindProperty(SupportsGet = true)]
    public int PageNumber { get; set; } = 1;

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        IQueryable<RadiusEnforcementLog> query = context.RadiusEnforcementLogs.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(SubjectId))
            query = query.Where(l => l.SubjectId != null && l.SubjectId.Contains(SubjectId));

        if (Kind.HasValue)
            query = query.Where(l => l.Kind == Kind.Value);

        TotalCount = await query.CountAsync(cancellationToken);

        CurrentPage = Math.Max(1, PageNumber);
        int skip = (CurrentPage - 1) * PageSize;

        Logs = await query
            .OrderByDescending(l => l.WhenRecorded)
            .Skip(skip)
            .Take(PageSize)
            .Select(l => new EnforcementItem
            {
                Id = l.Id,
                WhenRecorded = l.WhenRecorded,
                SubjectId = l.SubjectId,
                PeriodKey = l.PeriodKey,
                Kind = l.Kind,
                Succeeded = l.Succeeded,
                ResponseCode = l.ResponseCode,
                ErrorCause = l.ErrorCause,
                FailureReason = l.FailureReason,
                UserName = l.UserName,
                AcctSessionId = l.AcctSessionId,
                NasIpAddress = l.NasIpAddress,
                ClientId = l.ClientId,
            })
            .ToListAsync(cancellationToken);
    }

    public class EnforcementItem
    {
        public long Id { get; set; }

        public DateTime WhenRecorded { get; set; }

        /// <summary>展示用时的时间（标记为 UTC，交由 DateTimeOffset 显示模板换算到用户时区）。</summary>
        public DateTimeOffset WhenRecordedUtc => new(DateTime.SpecifyKind(WhenRecorded, DateTimeKind.Utc));

        public string? SubjectId { get; set; }

        public string? PeriodKey { get; set; }

        public RadiusEnforcementKind Kind { get; set; }

        public bool Succeeded { get; set; }

        public int? ResponseCode { get; set; }

        public int? ErrorCause { get; set; }

        public string? FailureReason { get; set; }

        public string? UserName { get; set; }

        public string? AcctSessionId { get; set; }

        public IPAddress? NasIpAddress { get; set; }

        public int ClientId { get; set; }
    }
}
