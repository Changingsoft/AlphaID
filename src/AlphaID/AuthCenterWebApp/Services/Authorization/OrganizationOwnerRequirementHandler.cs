using AlphaIdPlatform.Security;
using Microsoft.AspNetCore.Authorization;
using Organizational;

namespace AuthCenterWebApp.Services.Authorization;

/// <summary>
/// 用于处理用户是否是组织所有者的授权处理程序。
/// </summary>
public class OrganizationOwnerRequirementHandler(IOrganizationStore store) : AuthorizationHandler<OrganizationOwnerRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context,
        OrganizationOwnerRequirement requirement)
    {
        if (context.Resource is not HttpContext httpContext)
            return Task.CompletedTask;

        var anchor = httpContext.GetRouteValue("anchor")?.ToString();
        if (anchor == null)
            return Task.CompletedTask;

        var organization = store.Organizations.FirstOrDefault(o => o.Name == anchor);
        if (organization == null)
            return Task.CompletedTask;

        var userId = context.User.SubjectId();
        if (!string.IsNullOrEmpty(userId)
            && organization.Members.Any(m => m.PersonId == userId && m.IsOwner))
            context.Succeed(requirement);

        return Task.CompletedTask;
    }
}
