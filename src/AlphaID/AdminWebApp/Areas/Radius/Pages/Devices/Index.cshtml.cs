using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;

namespace AdminWebApp.Areas.Radius.Pages.Devices;

public class IndexModel(RadiusDbContext context) : PageModel
{
    public const int PageSize = 20;

    public IReadOnlyList<DeviceItem> Devices { get; set; } = [];

    /// <summary>
    /// 从编辑页重定向回来时携带的一次性提示（例如「设备已保存」）。
    /// </summary>
    [TempData]
    public string? ResultMessage { get; set; }

    public int TotalCount { get; set; }

    public int CurrentPage { get; set; } = 1;

    public int TotalPages => (int)Math.Ceiling(TotalCount / (double)PageSize);

    [BindProperty(SupportsGet = true)]
    [Display(Name = "Keywords", Prompt = "MAC address or name")]
    [StringLength(100, ErrorMessage = "Validate_StringLength")]
    public string? Keywords { get; set; }

    [BindProperty(SupportsGet = true)]
    public int PageNumber { get; set; } = 1;

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        IQueryable<RadiusDevice> query = context.RadiusDevices.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(Keywords))
        {
            string normalized = Keywords.Replace(":", "").Replace("-", "").Replace(".", "").ToLowerInvariant();
            query = query.Where(d => d.MacAddress.Contains(normalized) || (d.Name != null && d.Name.Contains(Keywords)));
        }

        TotalCount = await query.CountAsync(cancellationToken);

        CurrentPage = Math.Max(1, PageNumber);
        int skip = (CurrentPage - 1) * PageSize;

        Devices = await query
            .OrderBy(d => d.MacAddress)
            .Skip(skip)
            .Take(PageSize)
            .Select(d => new DeviceItem
            {
                Id = d.Id,
                MacAddress = d.MacAddress,
                Name = d.Name,
                Enabled = d.Enabled,
                Owner = d.Owner,
                SubjectId = d.SubjectId,
                WhenChanged = d.WhenChanged,
            })
            .ToListAsync(cancellationToken);
    }

    public class DeviceItem
    {
        public int Id { get; set; }

        public string MacAddress { get; set; } = null!;

        public string? Name { get; set; }

        public bool Enabled { get; set; }

        public string? Owner { get; set; }

        public string? SubjectId { get; set; }

        public DateTimeOffset WhenChanged { get; set; }
    }
}
