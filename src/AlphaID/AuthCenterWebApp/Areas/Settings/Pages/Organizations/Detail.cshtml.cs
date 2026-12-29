using AlphaIdPlatform.Security;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Organizational;
using System.ComponentModel.DataAnnotations;

namespace AuthCenterWebApp.Areas.Settings.Pages.Organizations;

public class DetailModel(IOrganizationStore store) : PageModel
{
    public Organizational.Organization Organization { get; set; } = null!;

    public UserMembership Membership { get; set; } = null!;

    [BindProperty]
    public InputModel Input { get; set; } = null!;

    public OrganizationOperationResult? Result { get; set; }

    public async Task<IActionResult> OnGetAsync(string? organizationId)
    {
        if (string.IsNullOrEmpty(organizationId))
            return NotFound();

        var organization = await store.FindByIdAsync(organizationId);
        if (organization == null)
            return NotFound();

        OrganizationMember? member = FindCurrentMember(organization);
        if (member == null)
            return NotFound();

        Organization = organization;
        Membership = ToMembership(organization, member);
        Input = new InputModel
        {
            Title = member.Title,
            Department = member.Department,
            Visibility = member.Visibility
        };
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(string? organizationId)
    {
        if (string.IsNullOrEmpty(organizationId))
            return NotFound();

        var organization = await store.FindByIdAsync(organizationId);
        if (organization == null)
            return NotFound();

        OrganizationMember? member = FindCurrentMember(organization);
        if (member == null)
            return NotFound();

        Organization = organization;
        if (!ModelState.IsValid)
        {
            Membership = ToMembership(organization, member);
            Input ??= new InputModel();
            return Page();
        }

        member.Title = string.IsNullOrWhiteSpace(Input.Title) ? null : Input.Title.Trim();
        member.Department = string.IsNullOrWhiteSpace(Input.Department) ? null : Input.Department.Trim();
        member.Visibility = Input.Visibility;
        Result = await store.UpdateAsync(organization);
        ModelState.Clear();

        Membership = ToMembership(organization, member);
        Input = new InputModel
        {
            Title = member.Title,
            Department = member.Department,
            Visibility = member.Visibility
        };
        return Page();
    }

    private OrganizationMember? FindCurrentMember(Organizational.Organization organization)
    {
        var userId = User.SubjectId();
        if (string.IsNullOrEmpty(userId))
            return null;
        return organization.Members.FirstOrDefault(m => m.PersonId == userId);
    }

    private static UserMembership ToMembership(Organizational.Organization organization, OrganizationMember member)
    {
        return new UserMembership
        {
            UserId = member.PersonId,
            OrganizationId = organization.Id,
            OrganizationName = organization.Name,
            Title = member.Title,
            Department = member.Department,
            Remark = member.Remark,
            IsOwner = member.IsOwner,
            Visibility = member.Visibility
        };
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
