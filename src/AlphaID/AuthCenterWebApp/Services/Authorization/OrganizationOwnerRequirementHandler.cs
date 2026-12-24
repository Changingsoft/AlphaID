using AlphaIdPlatform.Security;
using AuthCenterWebApp.Services;
using Microsoft.AspNetCore.Authorization;
using Organizational;

namespace AuthCenterWebApp.Services.Authorization;

/// <summary>
/// 用于处理用户是否可以管理组织的授权处理程序。组织的所有者或系统管理员可以通过。
/// </summary>
public class OrganizationOwnerRequirementHandler(
    IOrganizationStore store,
    OrganizationAccessService accessService) : AuthorizationHandler<OrganizationOwnerRequirement>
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

        if (accessService.CanManage(organization, context.User))
            context.Succeed(requirement);

        return Task.CompletedTask;
    }
}
