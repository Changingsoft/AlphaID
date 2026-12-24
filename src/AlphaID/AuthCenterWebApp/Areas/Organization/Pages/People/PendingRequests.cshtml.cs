using AlphaIdPlatform.Identity;
using AlphaIdPlatform.JoinOrgRequesting;
using AlphaIdPlatform.Security;
using AuthCenterWebApp.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Organizational;

namespace AuthCenterWebApp.Areas.Organization.Pages.People
{
    public class PendingRequestsModel(
        IOrganizationStore organizationStore,
        IJoinOrganizationRequestStore joinOrganizationRequestStore,
        JoinOrganizationManager joinOrganizationManager,
        IQueryableUserStore<NaturalPerson> userStore,
        OrganizationAccessService accessService) : PageModel
    {
        public IEnumerable<JoinOrgRequestViewModel> PendingRequests { get; set; } = [];

        public IActionResult OnGet(string anchor)
        {
            var organization = FindOrganization(anchor);
            if (organization == null)
                return NotFound();
            if (!accessService.CanManage(organization, User))
                return Forbid();

            InitPendingRequests(organization);
            return Page();
        }

        public async Task<IActionResult> OnPostAccept(string anchor, int id, bool accepted)
        {
            var organization = FindOrganization(anchor);
            if (organization == null)
                return NotFound();
            if (!accessService.CanManage(organization, User))
                return Forbid();

            var request = await joinOrganizationRequestStore.Requests
                .FirstOrDefaultAsync(r => r.Id == id && r.OrganizationId == organization.Id);
            if (request == null)
            {
                return NotFound();
            }
            await joinOrganizationManager.Audit(request, User.DisplayName(), accepted);
            return RedirectToPage();
        }

        private Organizational.Organization? FindOrganization(string anchor)
        {
            return organizationStore.Organizations.FirstOrDefault(o => o.Name == anchor);
        }

        private void InitPendingRequests(Organizational.Organization organization)
        {
            var requests = (from r in joinOrganizationRequestStore.Requests.Pending()
                            where r.OrganizationId == organization.Id
                            select r).ToList();
            var userIds = requests.Select(r => r.UserId).Distinct().ToList();
            var users = from user in userStore.Users
                        where userIds.Contains(user.Id)
                        select new { user.Id, user.UserName, user.Name };

            PendingRequests = from req in requests
                              join user in users on req.UserId equals user.Id
                              select new JoinOrgRequestViewModel
                              {
                                  Id = req.Id,
                                  PersonName = user.Name,
                                  UserName = user.UserName,
                                  OrganizationName = organization.Name,
                                  CreatedAt = req.WhenCreated
                              };
        }
    }

    public class JoinOrgRequestViewModel
    {
        public int Id { get; set; }

        public string PersonName { get; set; } = null!;

        public string UserName { get; set; } = null!;

        public string OrganizationName { get; set; } = null!;

        public DateTimeOffset CreatedAt { get; set; }
    }
}
