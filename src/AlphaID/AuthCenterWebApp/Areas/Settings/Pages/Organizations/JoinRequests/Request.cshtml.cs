using AlphaIdPlatform.JoinOrgRequesting;
using AlphaIdPlatform.Security;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Organizational;
using System.ComponentModel.DataAnnotations;

namespace AuthCenterWebApp.Areas.Settings.Pages.Organizations.JoinRequests
{
    public class RequestModel(
        JoinOrganizationManager joinOrganizationManager,
        IOrganizationStore store,
        IJoinOrganizationRequestStore joinRequestStore,
        IStringLocalizer<SharedResource> sharedLocalizer) : PageModel
    {
        [BindProperty]
        [Display(Name = "Organization name")]
        [Required(ErrorMessage = "Validate_Required")]
        public string OrganizationName { get; set; } = null!;

        public void OnGet()
        {
        }

        public async Task<IActionResult> OnPostAsync()
        {
            OrganizationName = OrganizationName?.Trim() ?? string.Empty;
            var userId = User.SubjectId()!;

            var org = await store.Organizations.Include(o => o.Members).FirstOrDefaultAsync(o => o.Name == OrganizationName);
            if (org == null)
            {
                ModelState.AddModelError(nameof(OrganizationName), sharedLocalizer["OrganizationNotFound"]);
            }
            else if (org.Members.Any(m => m.PersonId == userId))
            {
                ModelState.AddModelError(nameof(OrganizationName), sharedLocalizer["AlreadyOrganizationMember"]);
            }
            else if (await joinRequestStore.Requests.Pending().AnyAsync(r => r.OrganizationId == org.Id && r.UserId == userId))
            {
                ModelState.AddModelError(nameof(OrganizationName), sharedLocalizer["JoinRequestAlreadyPending"]);
            }

            if (!ModelState.IsValid)
                return Page();

            var request = new JoinOrganizationRequest(userId, org!.Name, org.Id);
            await joinOrganizationManager.Create(request);

            return RedirectToPage("Index");
        }
    }
}
