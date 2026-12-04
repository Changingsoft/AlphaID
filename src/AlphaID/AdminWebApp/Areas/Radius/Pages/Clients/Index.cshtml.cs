using AlphaId.Radius;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations;

namespace AdminWebApp.Areas.Radius.Pages.Clients;

public class IndexModel(RadiusDbContext context) : PageModel
{
    public const int PageSize = 20;

    public IReadOnlyList<ClientItem> Clients { get; set; } = [];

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
                AllowPasswordAuthentication = c.AllowPasswordAuthentication,
                AllowMacAuthentication = c.AllowMacAuthentication,
                AllowedProtocols = c.AllowedProtocols,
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

        public bool AllowPasswordAuthentication { get; set; }

        public bool AllowMacAuthentication { get; set; }

        public string? AllowedProtocols { get; set; }

        public DateTimeOffset WhenChanged { get; set; }
    }
}
