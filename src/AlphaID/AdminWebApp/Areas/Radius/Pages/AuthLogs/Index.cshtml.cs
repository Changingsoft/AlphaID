using AlphaId.Radius.Accounting;
using AlphaId.Radius.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;

namespace AdminWebApp.Areas.Radius.Pages.AuthLogs;

public class IndexModel(RadiusDbContext context) : PageModel
{
    public const int PageSize = 20;

    public IReadOnlyList<AuthLogItem> Logs { get; set; } = [];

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
    [Display(Name = "Result")]
    public bool? Succeeded { get; set; }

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
        IQueryable<RadiusAuthLog> query = context.RadiusAuthLogs.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(UserName))
            query = query.Where(l => l.UserName != null && l.UserName.Contains(UserName));

        if (!string.IsNullOrWhiteSpace(CallingStationId))
        {
            string normalized = MacAuthenticator.NormalizeMac(CallingStationId);
            query = query.Where(l => l.CallingStationId != null && l.CallingStationId.Contains(normalized));
        }

        if (Succeeded.HasValue)
            query = query.Where(l => l.Succeeded == Succeeded.Value);

        if (From.HasValue)
        {
            DateTimeOffset fromUtc = new DateTimeOffset(DateTime.SpecifyKind(From.Value, DateTimeKind.Utc));
            query = query.Where(l => l.WhenRecorded >= fromUtc);
        }

        if (To.HasValue)
        {
            DateTimeOffset toUtc = new DateTimeOffset(DateTime.SpecifyKind(To.Value, DateTimeKind.Utc));
            query = query.Where(l => l.WhenRecorded <= toUtc);
        }

        TotalCount = await query.CountAsync(cancellationToken);

        CurrentPage = Math.Max(1, PageNumber);
        int skip = (CurrentPage - 1) * PageSize;

        Logs = await query
            .OrderByDescending(l => l.WhenRecorded)
            .Skip(skip)
            .Take(PageSize)
            .Select(l => new AuthLogItem
            {
                Id = l.Id,
                AuthMethod = l.AuthMethod,
                ClientName = l.ClientName,
                SourceIp = l.SourceIp,
                UserName = l.UserName,
                CallingStationId = l.CallingStationId,
                Succeeded = l.Succeeded,
                FailureReason = l.FailureReason,
                WhenRecorded = l.WhenRecorded,
            })
            .ToListAsync(cancellationToken);
    }

    public class AuthLogItem
    {
        public long Id { get; set; }

        public RadiusAuthenticationMethod AuthMethod { get; set; }

        public string ClientName { get; set; } = string.Empty;

        public System.Net.IPAddress SourceIp { get; set; } = System.Net.IPAddress.None;

        public string? UserName { get; set; }

        public string? CallingStationId { get; set; }

        public bool Succeeded { get; set; }

        public string? FailureReason { get; set; }

        public DateTimeOffset WhenRecorded { get; set; }
    }
}
