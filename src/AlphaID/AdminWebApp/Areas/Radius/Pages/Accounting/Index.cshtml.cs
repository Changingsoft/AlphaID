using AlphaId.Radius.Accounting;
using AlphaId.Radius.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;

namespace AdminWebApp.Areas.Radius.Pages.Accounting;

public class IndexModel(RadiusDbContext context) : PageModel
{
    public const int PageSize = 20;

    public IReadOnlyList<AccountingItem> Sessions { get; set; } = [];

    public int TotalCount { get; set; }

    public int CurrentPage { get; set; } = 1;

    public int TotalPages => (int)Math.Ceiling(TotalCount / (double)PageSize);

    [BindProperty(SupportsGet = true)]
    [Display(Name = "User name")]
    [StringLength(100, ErrorMessage = "Validate_StringLength")]
    public string? UserName { get; set; }

    [BindProperty(SupportsGet = true)]
    [Display(Name = "MAC address")]
    [StringLength(100, ErrorMessage = "Validate_StringLength")]
    public string? CallingStationId { get; set; }

    [BindProperty(SupportsGet = true)]
    [Display(Name = "Status type")]
    public AccountingStatusType? StatusType { get; set; }

    [BindProperty(SupportsGet = true)]
    [Display(Name = "From")]
    public DateTime? From { get; set; }

    [BindProperty(SupportsGet = true)]
    [Display(Name = "To")]
    public DateTime? To { get; set; }

    [BindProperty(SupportsGet = true)]
    public int PageNumber { get; set; } = 1;

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        IQueryable<AccountingSession> query = context.AccountingSessions.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(UserName))
            query = query.Where(s => s.UserName != null && s.UserName.Contains(UserName));

        if (!string.IsNullOrWhiteSpace(CallingStationId))
        {
            string normalized = MacAuthenticator.NormalizeMac(CallingStationId);
            query = query.Where(s => s.CallingStationId != null && s.CallingStationId.Contains(normalized));
        }

        if (StatusType.HasValue)
            query = query.Where(s => s.StatusType == StatusType.Value);

        if (From.HasValue)
        {
            DateTimeOffset fromUtc = new DateTimeOffset(DateTime.SpecifyKind(From.Value, DateTimeKind.Utc));
            query = query.Where(s => s.WhenRecorded >= fromUtc);
        }

        if (To.HasValue)
        {
            DateTimeOffset toUtc = new DateTimeOffset(DateTime.SpecifyKind(To.Value, DateTimeKind.Utc));
            query = query.Where(s => s.WhenRecorded <= toUtc);
        }

        TotalCount = await query.CountAsync(cancellationToken);

        CurrentPage = Math.Max(1, PageNumber);
        int skip = (CurrentPage - 1) * PageSize;

        Sessions = await query
            .OrderByDescending(s => s.WhenRecorded)
            .Skip(skip)
            .Take(PageSize)
            .Select(s => new AccountingItem
            {
                Id = s.Id,
                StatusType = s.StatusType,
                UserName = s.UserName,
                CallingStationId = s.CallingStationId,
                AcctSessionId = s.AcctSessionId,
                SessionTime = s.SessionTime,
                InputOctets = s.InputOctets,
                OutputOctets = s.OutputOctets,
                TerminateCause = s.TerminateCause,
                NasIpAddress = s.NasIpAddress,
                WhenRecorded = s.WhenRecorded,
            })
            .ToListAsync(cancellationToken);
    }

    public class AccountingItem
    {
        public long Id { get; set; }

        public AccountingStatusType StatusType { get; set; }

        public string? UserName { get; set; }

        public string? CallingStationId { get; set; }

        public string? AcctSessionId { get; set; }

        public long? SessionTime { get; set; }

        public long? InputOctets { get; set; }

        public long? OutputOctets { get; set; }

        public AccountingTerminateCause? TerminateCause { get; set; }

        public System.Net.IPAddress? NasIpAddress { get; set; }

        public DateTimeOffset WhenRecorded { get; set; }
    }
}
