using AlphaIdPlatform.Oidc;
using AlphaIdPlatform.Security;
using Duende.IdentityModel;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;
using Organizational;

namespace AuthCenterWebApp.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize(policy: AuthorizationConstants.RequireMembershipScope)]
public class MembershipController(IOrganizationStore store, IPairwiseSubjectService pairwiseSubjectService) : ControllerBase
{
    /// <summary>
    /// 获取用户的组织成员信息。
    /// </summary>
    /// <returns></returns>
    [HttpGet]
    public async Task<ActionResult<IEnumerable<MembershipModel>>> GetMemberships()
    {
        var userId = User.SubjectId();
        if (userId == null)
            return Forbid();

        // 启用了结对的客户端，access token 中的 sub 是结对值，需按 (client_id, sub) 反查本地用户。
        var clientId = User.FindFirstValue(JwtClaimTypes.ClientId);
        if (!string.IsNullOrWhiteSpace(clientId))
        {
            string? localUserId = await pairwiseSubjectService.ResolveLocalSubjectIdAsync(clientId, userId);
            if (localUserId != null)
                userId = localUserId;
        }

        var memberships = from organization in store.Organizations
                          from member in organization.Members
                          where member.PersonId == userId
                          select new MembershipModel()
                          {
                              Department = member.Department,
                              Title = member.Title,
                              OrganizationName = organization.Name,
                              OrganizationId = organization.Id
                          };
        return Ok(memberships);
    }

    /// <summary>
    /// 组织成员信息。
    /// </summary>
    public class MembershipModel
    {
        /// <summary>
        /// 职务或称呼。
        /// </summary>
        public string? Title { get; set; }

        /// <summary>
        /// 部门。
        /// </summary>
        public string? Department { get; set; }

        /// <summary>
        /// 组织名称。
        /// </summary>
        public string OrganizationName { get; set; } = null!;

        /// <summary>
        /// 组织Id。
        /// </summary>
        public string OrganizationId { get; set; } = null!;
    }
}
