using AlphaIdPlatform.Admin;
using AlphaIdPlatform.Security;
using Organizational;
using System.Security.Claims;

namespace AuthCenterWebApp.Services;

/// <summary>
/// 组织管理权限判断：组织的所有者或系统管理员可以管理组织，其他用户只能以只读方式查看。
/// </summary>
public class OrganizationAccessService(UserInRoleManager userInRoleManager)
{
    /// <summary>
    /// 系统管理员角色名称（与 AdminWebApp 中的 Administrators 角色一致）。
    /// </summary>
    public const string AdministratorRoleName = "Administrators";

    /// <summary>
    /// 判断指定用户是否是系统管理员。
    /// </summary>
    public bool IsAdministrator(string? userId, ClaimsPrincipal? user = null)
    {
        if (user?.IsInRole(AdministratorRoleName) == true)
            return true;

        if (string.IsNullOrEmpty(userId))
            return false;

        return userInRoleManager.GetRoles(userId).Contains(AdministratorRoleName);
    }

    /// <summary>
    /// 判断指定用户是否是组织的所有者。
    /// </summary>
    public bool IsOwner(Organization organization, string? userId)
    {
        return !string.IsNullOrEmpty(userId)
               && organization.Members.Any(m => m.PersonId == userId && m.IsOwner);
    }

    /// <summary>
    /// 判断指定用户是否可以管理指定组织（所有者或系统管理员）。
    /// </summary>
    public bool CanManage(Organization organization, string? userId, ClaimsPrincipal? user = null)
    {
        return IsOwner(organization, userId) || IsAdministrator(userId, user);
    }

    /// <summary>
    /// 根据当前登录主体判断是否可以管理指定组织。
    /// </summary>
    public bool CanManage(Organization organization, ClaimsPrincipal? user)
    {
        return CanManage(organization, user?.SubjectId(), user);
    }
}
