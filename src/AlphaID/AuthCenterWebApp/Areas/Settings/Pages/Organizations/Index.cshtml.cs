using AlphaIdPlatform.JoinOrgRequesting;
using AlphaIdPlatform.Security;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Organizational;

namespace AuthCenterWebApp.Areas.Settings.Pages.Organizations;

public class IndexModel(
    OrganizationMemberManager memberManager,
    IJoinOrganizationRequestStore joinRequestStore,
    IOrganizationStore store,
    IStringLocalizer<SharedResource> sharedLocalizer) : PageModel
{
    public IEnumerable<UserMembership> Members { get; set; } = [];

    public IEnumerable<JoinOrganizationRequest> PendingJoinRequests { get; set; } = [];

    public Dictionary<string, int> PendingRequestsByOrganization { get; set; } = [];

    public OrganizationOperationResult? Result { get; set; }

    public IActionResult OnGet()
    {
        LoadPage();
        return Page();
    }

    public async Task<IActionResult> OnPostLeaveAsync(string organizationId)
    {
        var org = await store.FindByIdAsync(organizationId);
        if (org == null)
        {
            ModelState.AddModelError(nameof(organizationId), sharedLocalizer["OrganizationNotFound"]);
            LoadPage();
            return Page();
        }
        var member = org.Members.FirstOrDefault(m => m.PersonId == User.SubjectId()!);
        if (member == null)
        {
            ModelState.AddModelError(nameof(organizationId), sharedLocalizer["NotOrganizationMember"]);
            LoadPage();
            return Page();
        }
        if (member.IsOwner)
        {
            ModelState.AddModelError(nameof(organizationId), sharedLocalizer["OrganizationOwnerCannotLeave"]);
            LoadPage();
            return Page();
        }
        org.Members.Remove(member);
        Result = await store.UpdateAsync(org);
        LoadPage();
        return Page();
    }

    public async Task<IActionResult> OnPostCancelRequestAsync(int id)
    {
        var userId = User.SubjectId()!;
        JoinOrganizationRequest? request = await joinRequestStore.Requests.Pending()
            .FirstOrDefaultAsync(r => r.Id == id && r.UserId == userId);
        if (request == null)
            return NotFound();
        await joinRequestStore.DeleteAsync(request);
        return RedirectToPage();
    }

    private void LoadPage()
    {
        var userId = User.SubjectId()!;
        var members = memberManager.GetVisibleMembersOf(userId, userId).ToList();
        Members = members;
        PendingJoinRequests = joinRequestStore.Requests.Pending()
            .Where(r => r.UserId == userId)
            .OrderByDescending(r => r.WhenCreated)
            .ToList();
        var ownedOrganizationIds = members.Where(m => m.IsOwner).Select(m => m.OrganizationId).ToList();
        PendingRequestsByOrganization = joinRequestStore.Requests.Pending()
            .Where(r => ownedOrganizationIds.Contains(r.OrganizationId))
            .GroupBy(r => r.OrganizationId)
            .Select(g => new { OrganizationId = g.Key, Count = g.Count() })
            .ToDictionary(x => x.OrganizationId, x => x.Count);
    }
}
