using AlphaIdPlatform.Identity;
using AlphaIdPlatform.Security;
using AlphaIdPlatform.Subjects;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Organizational;

namespace AuthCenterWebApp.Areas.Organization.Pages.People;

public class IndexModel(IOrganizationStore organizationStore,
    UserManager<NaturalPerson> personManager) : PageModel
{
    public Organizational.Organization Organization { get; set; } = null!;

    public IEnumerable<MemberViewModel> Members { get; set; } = [];

    /// <summary>
    /// 判断当前访问者是否是组织的所有者。
    /// </summary>
    public bool VisitorIsOwner { get; set; }

    public OrganizationOperationResult? Result { get; set; }

    public Task<IActionResult> OnGetAsync(string anchor)
    {
        var organization = FindOrganization(anchor);
        if (organization == null)
            return Task.FromResult<IActionResult>(NotFound());

        LoadPage(organization);
        return Task.FromResult<IActionResult>(Page());
    }

    public async Task<IActionResult> OnPostLeaveAsync(string anchor, string personId)
    {
        var organization = FindOrganization(anchor);
        if (organization == null)
            return NotFound();

        // 移出成员只允许组织的所有者执行。
        if (!IsOwner(organization))
            return Forbid();

        var your = organization.Members.FirstOrDefault(m => m.PersonId == personId);
        if (your == null)
        {
            LoadPage(organization);
            return Page();
        }

        organization.Members.Remove(your);
        Result = await organizationStore.UpdateAsync(organization);
        LoadPage(organization);
        return Page();
    }

    public async Task<IActionResult> OnPostSetOwner(string anchor, string personId)
    {
        var organization = FindOrganization(anchor);
        if (organization == null)
            return NotFound();

        if (!IsOwner(organization))
            return Forbid();

        var your = organization.Members.FirstOrDefault(m => m.PersonId == personId);
        if (your == null)
        {
            LoadPage(organization);
            return Page();
        }

        your.IsOwner = true;
        Result = await organizationStore.UpdateAsync(organization);
        LoadPage(organization);
        return Page();
    }

    public async Task<IActionResult> OnPostUnsetOwner(string anchor, string personId)
    {
        var organization = FindOrganization(anchor);
        if (organization == null)
            return NotFound();

        if (!IsOwner(organization))
            return Forbid();

        var your = organization.Members.FirstOrDefault(m => m.PersonId == personId);
        if (your == null)
        {
            LoadPage(organization);
            return Page();
        }

        your.IsOwner = false;
        Result = await organizationStore.UpdateAsync(organization);
        LoadPage(organization);
        return Page();
    }

    private Organizational.Organization? FindOrganization(string anchor)
    {
        return organizationStore.Organizations.FirstOrDefault(o => o.Name == anchor);
    }

    private bool IsOwner(Organizational.Organization organization)
    {
        var userId = User.SubjectId();
        return !string.IsNullOrEmpty(userId)
               && organization.Members.Any(m => m.PersonId == userId && m.IsOwner);
    }

    private void LoadPage(Organizational.Organization organization)
    {
        var visitorId = User.SubjectId();
        Organization = organization;
        VisitorIsOwner = IsOwner(organization);
        Members = GetMembers(organization, visitorId);
    }

    private IEnumerable<MemberViewModel> GetMembers(Organizational.Organization organization, string? visitorId)
    {
        var userIds = organization.Members.VisibleMembers(visitorId).Select(m => m.PersonId).ToList();
        var users = personManager.Users.Where(u => userIds.Contains(u.Id)).Select(u => new { u.Id, u.UserName, u.Name }).ToList();
        return from member in organization.Members.VisibleMembers(visitorId)
               join user in users on member.PersonId equals user.Id
               select new MemberViewModel
               {
                   UserId = user.Id,
                   UserName = user.UserName,
                   DisplayName = user.Name,
                   Department = member.Department,
                   Title = member.Title,
                   Remark = member.Remark,
                   Visibility = member.Visibility,
                   IsOwner = member.IsOwner
               };
    }

    public class MemberViewModel
    {
        public string UserName { get; set; } = null!;

        public MembershipVisibility Visibility { get; set; }

        public bool IsOwner { get; set; }

        public string UserId { get; set; } = null!;

        public string? Title { get; set; }

        public string? Department { get; set; }

        public string? Remark { get; set; }

        public string? DisplayName { get; set; }
    }
}
