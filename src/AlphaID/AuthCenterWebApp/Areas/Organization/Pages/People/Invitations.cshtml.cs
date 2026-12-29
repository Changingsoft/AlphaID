using AlphaIdPlatform.Invitations;
using AlphaIdPlatform.Security;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Organizational;

namespace AuthCenterWebApp.Areas.Organization.Pages.People
{
    public class InvitationsModel(JoinOrganizationInvitationManager manager, IOrganizationStore organizationStore) : PageModel
    {
        public IEnumerable<JoinOrganizationInvitation> Invitations { get; set; } = [];

        public OrganizationOperationResult? Result { get; set; }

        public IActionResult OnGet(string anchor)
        {
            var organization = FindOrganization(anchor);
            if (organization == null)
                return NotFound();
            if (!organization.Members.Any(m => m.PersonId == User.SubjectId() && m.IsOwner))
                return Forbid();

            Invitations = manager.GetIssuedInvitations(organization.Id);
            return Page();
        }

        public async Task<IActionResult> OnPostRevoke(string anchor, int invitationId)
        {
            var organization = FindOrganization(anchor);
            if (organization == null)
                return NotFound();
            if (!organization.Members.Any(m => m.PersonId == User.SubjectId() && m.IsOwner))
                return Forbid();

            JoinOrganizationInvitation? invitation = await manager.FindById(invitationId);
            if (invitation == null || invitation.OrganizationId != organization.Id)
                return NotFound();

            Result = await manager.Revoke(invitation);
            Invitations = manager.GetIssuedInvitations(organization.Id);
            return Page();
        }

        private Organizational.Organization? FindOrganization(string anchor)
        {
            return organizationStore.Organizations.FirstOrDefault(o => o.Name == anchor);
        }
    }
}
