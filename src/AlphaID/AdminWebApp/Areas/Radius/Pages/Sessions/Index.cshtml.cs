using AlphaId.Radius.Accounting;
using AlphaId.Radius.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
using System.Net;

namespace AdminWebApp.Areas.Radius.Pages.Sessions;

public class IndexModel(RadiusDbContext context) : PageModel
{
    public const int PageSize = 20;

    public IReadOnlyList<SessionItem> Sessions { get; set; } = [];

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
    [Display(Name = "Status")]
    public RadiusSessionStatus? Status { get; set; } = RadiusSessionStatus.Online;

    [BindProperty(SupportsGet = true)]
    public int PageNumber { get; set; } = 1;

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        IQueryable<RadiusSession> query = context.RadiusSessions.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(UserName))
            query = query.Where(s => s.UserName != null && s.UserName.Contains(UserName));

        if (!string.IsNullOrWhiteSpace(CallingStationId))
        {
            string normalized = MacAuthenticator.NormalizeMac(CallingStationId);
            query = query.Where(s => s.CallingStationId != null && s.CallingStationId.Contains(normalized));
        }

        if (Status.HasValue)
            query = query.Where(s => s.Status == Status.Value);

        TotalCount = await query.CountAsync(cancellationToken);

        CurrentPage = Math.Max(1, PageNumber);
        int skip = (CurrentPage - 1) * PageSize;

        Sessions = await query
            .OrderByDescending(s => s.LastSeenAt)
            .Skip(skip)
            .Take(PageSize)
            .Select(s => new SessionItem
            {
                Id = s.Id,
                Status = s.Status,
                SubjectId = s.SubjectId,
                UserName = s.UserName,
                CallingStationId = s.CallingStationId,
                AcctSessionId = s.AcctSessionId,
                NasIpAddress = s.NasIpAddress,
                FramedIpAddress = s.FramedIpAddress,
                StartedAt = s.StartedAt,
                LastSeenAt = s.LastSeenAt,
                SessionTime = s.SessionTime,
                InputOctets = s.InputOctets,
                OutputOctets = s.OutputOctets,
            })
            .ToListAsync(cancellationToken);
    }

    public class SessionItem
    {
        public long Id { get; set; }

        public RadiusSessionStatus Status { get; set; }

        public string? SubjectId { get; set; }

        public string? UserName { get; set; }

        public string? CallingStationId { get; set; }

        public string? AcctSessionId { get; set; }

        public IPAddress? NasIpAddress { get; set; }

        public IPAddress? FramedIpAddress { get; set; }

        public DateTimeOffset StartedAt { get; set; }

        public DateTimeOffset LastSeenAt { get; set; }

        public long SessionTime { get; set; }

        public long InputOctets { get; set; }

        public long OutputOctets { get; set; }
    }
}
