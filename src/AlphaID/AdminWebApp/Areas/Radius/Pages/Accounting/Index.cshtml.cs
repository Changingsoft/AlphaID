using AlphaId.Radius.Accounting;
using AlphaId.Radius.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;
using System.Globalization;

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

        // 超出范围的页码（筛选后总数变少或手工改 URL）收敛到有效范围，避免展示空页。
        CurrentPage = Math.Clamp(PageNumber, 1, Math.Max(1, TotalPages));
        int skip = (CurrentPage - 1) * PageSize;

        Sessions = await query
            // 同一时刻的记录很多（并发计费报文），必须加 Id 作为兜底排序，保证翻页不重不漏。
            .OrderByDescending(s => s.WhenRecorded)
            .ThenByDescending(s => s.Id)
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

    /// <summary>
    /// 生成分页导航中要显示的页码；<see langword="null"/> 表示省略号。
    /// </summary>
    /// <remarks>
    /// 只展示当前页附近的有限页码，并保留首页/末页，避免日志量增大后渲染成百上千个页码链接。
    /// </remarks>
    public IEnumerable<int?> GetPageNumbers()
    {
        if (TotalPages <= 0)
            return [];

        const int window = 2;
        List<int?> pages = [];
        int start = Math.Max(1, CurrentPage - window);
        int end = Math.Min(TotalPages, CurrentPage + window);

        if (start > 1)
        {
            pages.Add(1);
            if (start > 2)
                pages.Add(null);
        }
        for (int i = start; i <= end; i++)
            pages.Add(i);
        if (end < TotalPages)
        {
            if (end < TotalPages - 1)
                pages.Add(null);
            pages.Add(TotalPages);
        }
        return pages;
    }

    /// <summary>
    /// 生成翻页链接需要保留的查询参数（筛选条件 + 目标页码）。
    /// </summary>
    public IDictionary<string, string> GetPaginationRouteValues(int pageNumber)
    {
        Dictionary<string, string> values = new()
        {
            ["pagenumber"] = pageNumber.ToString(CultureInfo.InvariantCulture),
        };
        if (!string.IsNullOrWhiteSpace(UserName))
            values["username"] = UserName;
        if (!string.IsNullOrWhiteSpace(CallingStationId))
            values["callingstationid"] = CallingStationId;
        if (StatusType.HasValue)
            values["statustype"] = StatusType.Value.ToString();
        if (From.HasValue)
            values["from"] = From.Value.ToString("s", CultureInfo.InvariantCulture);
        if (To.HasValue)
            values["to"] = To.Value.ToString("s", CultureInfo.InvariantCulture);
        return values;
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
