using AlphaIdPlatform.Invitations;
using AlphaIdPlatform.Security;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Organizational;

namespace AuthCenterWebApp.Areas.Settings.Pages.Invitations;

public class IndexModel(
    JoinOrganizationInvitationManager invitationManager,
    IOrganizationStore organizationStore) : PageModel
{
    public IEnumerable<InvitationViewModel> Invitations { get; set; } = [];

    public OrganizationOperationResult? Result { get; set; }

    public IActionResult OnGet()
    {
        LoadInvitations();
        return Page();
    }

    public async Task<IActionResult> OnPostAcceptAsync(int id, MembershipVisibility visibility)
    {
        JoinOrganizationInvitation? invitation = FindPendingInvitation(id);
        if (invitation == null)
            return NotFound();
        invitation.ExpectVisibility = visibility;
        Result = await invitationManager.AcceptAsync(invitation);
        LoadInvitations();
        return Page();
    }

    public async Task<IActionResult> OnPostRefuseAsync(int id)
    {
        JoinOrganizationInvitation? invitation = FindPendingInvitation(id);
        if (invitation == null)
            return NotFound();
        Result = await invitationManager.RefuseAsync(invitation);
        LoadInvitations();
        return Page();
    }

    private JoinOrganizationInvitation? FindPendingInvitation(int id)
    {
        var userId = User.SubjectId()!;
        return invitationManager.GetPendingInvitations(userId).FirstOrDefault(i => i.Id == id);
    }

    private void LoadInvitations()
    {
        var userId = User.SubjectId()!;
        var pending = invitationManager.GetPendingInvitations(userId)
            .OrderByDescending(i => i.WhenCreated)
            .ToList();
        var organizationIds = pending.Select(i => i.OrganizationId).Distinct().ToList();
        Dictionary<string, string> organizationNames = organizationStore.Organizations
            .Where(o => organizationIds.Contains(o.Id))
            .Select(o => new { o.Id, o.Name })
            .ToDictionary(o => o.Id, o => o.Name);
        Invitations = pending.Select(i => new InvitationViewModel
        {
            Id = i.Id,
            OrganizationName = organizationNames.GetValueOrDefault(i.OrganizationId, i.OrganizationId),
            Inviter = i.Inviter,
            WhenCreated = i.WhenCreated,
            ExpectVisibility = i.ExpectVisibility
        }).ToList();
    }

    public class InvitationViewModel
    {
        public int Id { get; set; }

        public string OrganizationName { get; set; } = null!;

        public string Inviter { get; set; } = null!;

        public DateTimeOffset WhenCreated { get; set; }

        public MembershipVisibility ExpectVisibility { get; set; }
    }
}
