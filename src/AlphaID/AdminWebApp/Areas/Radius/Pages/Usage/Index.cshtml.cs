using AlphaId.Radius.Accounting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;

namespace AdminWebApp.Areas.Radius.Pages.Usage;

public class IndexModel(RadiusDbContext context) : PageModel
{
    public IReadOnlyList<UsageItem> Usages { get; set; } = [];

    [BindProperty(SupportsGet = true)]
    [Display(Name = "Period")]
    [StringLength(7)]
    public string? Period { get; set; }

    [BindProperty(SupportsGet = true)]
    [Display(Name = "User name")]
    [StringLength(100, ErrorMessage = "Validate_StringLength")]
    public string? UserName { get; set; }

    /// <summary>规范化后的计费周期键（yyyyMM）。</summary>
    public string PeriodKey { get; private set; } = string.Empty;

    /// <summary>month 输入框使用的回填值（yyyy-MM）。</summary>
    public string PeriodValue => PeriodKey.Length == 6 ? $"{PeriodKey[..4]}-{PeriodKey[4..]}" : PeriodKey;

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        TimeZoneInfo timeZone = BillingPeriod.ResolveTimeZone(null);
        PeriodKey = NormalizePeriod(Period, timeZone);

        IQueryable<RadiusSession> query = context.RadiusSessions
            .AsNoTracking()
            .Where(s => s.PeriodKey == PeriodKey);

        if (!string.IsNullOrWhiteSpace(UserName))
        {
            query = query.Where(s => (s.UserName != null && s.UserName.Contains(UserName))
                                     || (s.SubjectId != null && s.SubjectId.Contains(UserName)));
        }

        Usages = await query
            .GroupBy(s => new { s.SubjectId, s.UserName })
            .Select(g => new UsageItem
            {
                SubjectId = g.Key.SubjectId,
                UserName = g.Key.UserName,
                SessionCount = g.Count(),
                OnlineCount = g.Count(s => s.Status == RadiusSessionStatus.Online),
                InputOctets = g.Sum(s => s.InputOctets),
                OutputOctets = g.Sum(s => s.OutputOctets),
                SessionTime = g.Sum(s => s.SessionTime),
            })
            .OrderByDescending(u => u.InputOctets + u.OutputOctets)
            .ToListAsync(cancellationToken);
    }

    private static string NormalizePeriod(string? period, TimeZoneInfo timeZone)
    {
        if (!string.IsNullOrWhiteSpace(period))
        {
            string[] parts = period.Split('-');
            if (parts.Length == 2
                && int.TryParse(parts[0], out int year)
                && int.TryParse(parts[1], out int month)
                && year is >= 2000 and <= 9999
                && month is >= 1 and <= 12)
            {
                return $"{year:D4}{month:D2}";
            }
        }

        return BillingPeriod.GetPeriodKey(DateTimeOffset.UtcNow, timeZone);
    }

    public class UsageItem
    {
        public string? SubjectId { get; set; }

        public string? UserName { get; set; }

        public int SessionCount { get; set; }

        public int OnlineCount { get; set; }

        public long InputOctets { get; set; }

        public long OutputOctets { get; set; }

        public long SessionTime { get; set; }
    }
}
