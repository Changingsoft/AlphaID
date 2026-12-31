using AlphaIdPlatform.Identity;
using AlphaIdPlatform.Oidc;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AdminWebApp.Areas.UserManagement.Pages.Detail;

/// <summary>
/// 用户详情 - OIDC 依赖方：只读展示该用户的结对主体标识记录（含已重置的历史行）。
/// </summary>
public class OidcClientsModel(
    UserManager<NaturalPerson> userManager,
    IPairwiseSubjectService pairwiseSubjectService,
    ConfigurationDbContext configurationDbContext) : PageModel
{
    /// <summary>用户。</summary>
    public NaturalPerson Person { get; private set; } = null!;

    /// <summary>路由锚点（用户 ID）。</summary>
    public string Anchor { get; private set; } = null!;

    /// <summary>结对记录行。</summary>
    public IReadOnlyList<Row> Rows { get; private set; } = [];

    /// <inheritdoc />
    public async Task<IActionResult> OnGetAsync(string anchor, CancellationToken cancellationToken)
    {
        NaturalPerson? person = await userManager.FindByIdAsync(anchor);
        if (person == null)
            return NotFound();

        Person = person;
        Anchor = anchor;

        List<PairwiseSubject> mappings = await pairwiseSubjectService.PairwiseSubjects
            .AsNoTracking()
            .Where(p => p.SubjectId == person.Id)
            .OrderByDescending(p => p.CreatedAt)
            .ToListAsync(cancellationToken);

        string[] clientIds = mappings.Select(m => m.ClientId).Distinct().ToArray();
        Dictionary<string, string?> clientNames = clientIds.Length == 0
            ? []
            : await configurationDbContext.Clients
                .AsNoTracking()
                .Where(c => clientIds.Contains(c.ClientId))
                .ToDictionaryAsync(c => c.ClientId, c => c.ClientName, cancellationToken);

        Rows = mappings.Select(m => new Row
        {
            ClientId = m.ClientId,
            ClientName = clientNames.GetValueOrDefault(m.ClientId) ?? m.ClientId,
            PairwiseSubjectId = m.PairwiseSubjectId,
            CreatedAt = m.CreatedAt,
            LastIssuedAt = m.LastIssuedAt,
            ResetAt = m.ResetAt,
        }).ToList();
        return Page();
    }

    /// <summary>展示行。</summary>
    public class Row
    {
        /// <summary>客户端标识。</summary>
        public string ClientId { get; init; } = null!;

        /// <summary>客户端名称。</summary>
        public string ClientName { get; init; } = null!;

        /// <summary>结对 sub。</summary>
        public string PairwiseSubjectId { get; init; } = null!;

        /// <summary>首次生成时间。</summary>
        public DateTimeOffset CreatedAt { get; init; }

        /// <summary>最近签发时间。</summary>
        public DateTimeOffset LastIssuedAt { get; init; }

        /// <summary>重置时间；为空表示活跃。</summary>
        public DateTimeOffset? ResetAt { get; init; }
    }
}
