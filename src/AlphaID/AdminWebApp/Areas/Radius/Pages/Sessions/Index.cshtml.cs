using AlphaId.Radius;
using AlphaId.Radius.Accounting;
using AlphaId.Radius.Authentication;
using AlphaId.Radius.CoA;
using AlphaId.Radius.Quota;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using System.ComponentModel.DataAnnotations;
using System.Net;

namespace AdminWebApp.Areas.Radius.Pages.Sessions;

public class IndexModel(
    RadiusDbContext context,
    IRadiusDynamicAuthorizationSender dynamicAuthorizationSender,
    IStringLocalizer<SharedResource> localizer) : PageModel
{
    public const int PageSize = 20;

    public IReadOnlyList<SessionItem> Sessions { get; set; } = [];

    /// <summary>
    /// 强制下线操作后返回列表页显示的一次性提示。
    /// </summary>
    [TempData]
    public string? ResultMessage { get; set; }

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

    public async Task<IActionResult> OnPostDisconnectAsync(long anchor, CancellationToken cancellationToken)
    {
        RadiusSession? session = await context.RadiusSessions
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == anchor, cancellationToken);
        if (session == null)
            return NotFound();

        RadiusCoAResult result;
        if (session.Status != RadiusSessionStatus.Online)
        {
            result = RadiusCoAResult.Failure(localizer["Session is no longer online."]);
        }
        else
        {
            RadiusClient? client = await context.RadiusClients
                .AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == session.ClientId, cancellationToken);
            if (client == null)
            {
                result = RadiusCoAResult.Failure(localizer["NAS client for the session does not exist."]);
            }
            else if (!client.SupportsCoA)
            {
                result = RadiusCoAResult.Failure(localizer["The NAS client does not support CoA; it cannot be disconnected remotely."]);
            }
            else
            {
                IPAddress? nasAddress = session.NasIpAddress;
                if (nasAddress == null && IPAddress.TryParse(client.IpAddress, out IPAddress? parsed))
                    nasAddress = parsed;

                result = nasAddress == null
                    ? RadiusCoAResult.Failure(localizer["Unable to determine the NAS address."])
                    : await dynamicAuthorizationSender.SendDisconnectAsync(
                        client, nasAddress, session.UserName, session.AcctSessionId, session.FramedIpAddress, cancellationToken);
            }
        }

        DateTime nowUtc = DateTime.UtcNow;
        if (result.Succeeded)
        {
            DateTimeOffset closedAt = new(nowUtc, TimeSpan.Zero);
            await context.RadiusSessions
                .Where(s => s.Id == session.Id && s.Status == RadiusSessionStatus.Online)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.Status, RadiusSessionStatus.Closed)
                    .SetProperty(x => x.ClosedAt, closedAt)
                    .SetProperty(x => x.TerminateCause, AccountingTerminateCause.AdminReset), cancellationToken);
        }

        context.RadiusEnforcementLogs.Add(new RadiusEnforcementLog(
            session.SubjectId,
            session.PeriodKey,
            session.Id,
            session.AcctSessionId,
            session.ClientId,
            session.NasIpAddress,
            session.UserName,
            RadiusEnforcementKind.ManualDisconnect,
            result.Succeeded,
            result.ResponseCode.HasValue ? (int)result.ResponseCode.Value : null,
            result.ErrorCause,
            result.FailureReason,
            nowUtc));
        await context.SaveChangesAsync(cancellationToken);

        ResultMessage = result.Succeeded
            ? localizer["Disconnect succeeded."]
            : localizer["Disconnect failed: {0}", result.FailureReason ?? string.Empty];
        return RedirectToPage("Index");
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
