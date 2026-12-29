using AlphaIdPlatform.Invitations;
using Microsoft.AspNetCore.Mvc;
using Organizational;

namespace AuthCenterWebApp.Components;

public class ReceivedInvitations(JoinOrganizationInvitationManager manager, IOrganizationStore organizationStore) : ViewComponent
{
    public IViewComponentResult Invoke(string personId)
    {
        var invitations = manager.GetPendingInvitations(personId).ToList();
        var organizationIds = invitations.Select(i => i.OrganizationId).Distinct().ToList();
        Dictionary<string, string> organizationNames = organizationStore.Organizations
            .Where(o => organizationIds.Contains(o.Id))
            .Select(o => new { o.Id, o.Name })
            .ToDictionary(o => o.Id, o => o.Name);
        var model = invitations.Select(i => new ReceivedInvitationViewModel
        {
            Id = i.Id,
            Inviter = i.Inviter,
            OrganizationName = organizationNames.GetValueOrDefault(i.OrganizationId, i.OrganizationId)
        }).ToList();
        return View(model);
    }

    public class ReceivedInvitationViewModel
    {
        public int Id { get; set; }

        public string Inviter { get; set; } = null!;

        public string OrganizationName { get; set; } = null!;
    }
}
