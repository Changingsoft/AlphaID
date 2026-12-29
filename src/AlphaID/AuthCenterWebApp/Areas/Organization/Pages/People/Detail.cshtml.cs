using AlphaIdPlatform.Identity;
using AlphaIdPlatform.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Organizational;
using System.ComponentModel.DataAnnotations;

namespace AuthCenterWebApp.Areas.Organization.Pages.People;

/// <summary>
/// 组织所有者查看并设置某个成员的称呼、部门与可见性。
/// </summary>
public class DetailModel(
    IOrganizationStore organizationStore,
    UserManager<NaturalPerson> personManager) : PageModel
{
    public Organizational.Organization Organization { get; set; } = null!;

    public OrganizationMember Member { get; set; } = null!;

    public string DisplayName { get; set; } = null!;

    public string UserName { get; set; } = null!;

    [BindProperty]
    public InputModel Input { get; set; } = null!;

    public OrganizationOperationResult? Result { get; set; }

    public async Task<IActionResult> OnGetAsync(string anchor, string personId)
    {
        var organization = FindOrganization(anchor);
        if (organization == null)
            return NotFound();
        if (!IsOwner(organization))
            return Forbid();

        OrganizationMember? member = organization.Members.FirstOrDefault(m => m.PersonId == personId);
        if (member == null)
            return NotFound();

        Organization = organization;
        Member = member;
        await LoadPersonAsync(personId);
        Input = new InputModel
        {
            Title = member.Title,
            Department = member.Department,
            Visibility = member.Visibility
        };
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(string anchor, string personId)
    {
        var organization = FindOrganization(anchor);
        if (organization == null)
            return NotFound();
        if (!IsOwner(organization))
            return Forbid();

        OrganizationMember? member = organization.Members.FirstOrDefault(m => m.PersonId == personId);
        if (member == null)
            return NotFound();

        Organization = organization;
        Member = member;
        await LoadPersonAsync(personId);
        if (!ModelState.IsValid)
        {
            Input ??= new InputModel();
            return Page();
        }

        member.Title = string.IsNullOrWhiteSpace(Input.Title) ? null : Input.Title.Trim();
        member.Department = string.IsNullOrWhiteSpace(Input.Department) ? null : Input.Department.Trim();
        member.Visibility = Input.Visibility;
        Result = await organizationStore.UpdateAsync(organization);
        ModelState.Clear();
        Input = new InputModel
        {
            Title = member.Title,
            Department = member.Department,
            Visibility = member.Visibility
        };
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

    private async Task LoadPersonAsync(string personId)
    {
        NaturalPerson? person = await personManager.FindByIdAsync(personId);
        UserName = person?.UserName ?? personId;
        DisplayName = person?.Name ?? UserName;
    }

    public class InputModel
    {
        [Display(Name = "Member title")]
        [StringLength(50, ErrorMessage = "Validate_StringLength")]
        public string? Title { get; set; }

        [Display(Name = "Department")]
        [StringLength(50, ErrorMessage = "Validate_StringLength")]
        public string? Department { get; set; }

        [Display(Name = "Membership visibility")]
        public MembershipVisibility Visibility { get; set; }
    }
}
