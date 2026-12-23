using AlphaId.Radius.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;

namespace AdminWebApp.Areas.Radius.Pages.Clients;

public class IndexModel(RadiusDbContext context) : PageModel
{
    public const int PageSize = 20;

    public IReadOnlyList<ClientItem> Clients { get; set; } = [];

    /// <summary>
    /// 从编辑页重定向回来时携带的一次性提示（例如「客户端已保存」）。
    /// </summary>
    [TempData]
    public string? ResultMessage { get; set; }

    public int TotalCount { get; set; }

    public int CurrentPage { get; set; } = 1;

    public int TotalPages => (int)Math.Ceiling(TotalCount / (double)PageSize);

    [BindProperty(SupportsGet = true)]
    [Display(Name = "Keywords", Prompt = "Name or IP address")]
    [StringLength(100, ErrorMessage = "Validate_StringLength")]
    public string? Keywords { get; set; }

    [BindProperty(SupportsGet = true)]
    public int PageNumber { get; set; } = 1;

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        IQueryable<RadiusClient> query = context.RadiusClients.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(Keywords))
        {
            query = query.Where(c => c.Name.Contains(Keywords) || c.IpAddress.Contains(Keywords));
        }

        TotalCount = await query.CountAsync(cancellationToken);

        CurrentPage = Math.Max(1, PageNumber);
        int skip = (CurrentPage - 1) * PageSize;

        Clients = await query
            .OrderBy(c => c.Name)
            .Skip(skip)
            .Take(PageSize)
            .Select(c => new ClientItem
            {
                Id = c.Id,
                Name = c.Name,
                IpAddress = c.IpAddress,
                Enabled = c.Enabled,
                AllowedAuthenticationMethods = c.AllowedAuthenticationMethods,
                WhenCreated = c.WhenCreated,
                WhenChanged = c.WhenChanged,
            })
            .ToListAsync(cancellationToken);
    }

    public class ClientItem
    {
        public int Id { get; set; }

        public string Name { get; set; } = null!;

        public string IpAddress { get; set; } = null!;

        public bool Enabled { get; set; }

        public RadiusAuthenticationMethodFlags AllowedAuthenticationMethods { get; set; }

        /// <summary>创建时间；当 <see cref="WhenChanged"/> 为默认值时作为修改时间的回退值。</summary>
        public DateTimeOffset WhenCreated { get; set; }

        public DateTimeOffset WhenChanged { get; set; }

        /// <summary>
        /// 展示用修改时间：历史数据的 <see cref="WhenChanged"/> 可能是 default(DateTimeOffset)，回退到创建时间。
        /// </summary>
        public DateTimeOffset LastChanged => WhenChanged == default ? WhenCreated : WhenChanged;
    }
}
