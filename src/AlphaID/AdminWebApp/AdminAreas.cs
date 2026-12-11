namespace AdminWebApp;

/// <summary>
/// 管理中心的区域（Areas）清单。
/// </summary>
/// <remarks>
/// <para>
/// Razor Pages 的 <c>AuthorizeFolder("/")</c> 只作用于站点根目录，<b>不会</b>覆盖 <c>Areas/</c> 下的页面。
/// 所以每个区域都要在 <c>Program.cs</c> 里用 <c>AuthorizeAreaFolder</c> 单独登记，
/// 否则该区域可以被匿名读取、甚至匿名提交（RADIUS 区域一度就是这种状态）。
/// </para>
/// <para>
/// <c>AdminWebApp.Tests</c> 里有一条守卫测试，断言 <c>Areas/</c> 下真实存在的每个目录都出现在本清单中：
/// 新增区域若忘了登记会直接测试失败，而不是静默地对匿名用户开放。
/// </para>
/// </remarks>
public static class AdminAreas
{
    /// <summary>OpenID Connect 配置（客户端、作用域、身份资源等）。</summary>
    public const string OpenIdConnect = "OpenIDConnect";

    /// <summary>组织管理。</summary>
    public const string OrganizationManagement = "OrganizationManagement";

    /// <summary>RADIUS 客户端、设备、计费与认证日志。</summary>
    public const string Radius = "Radius";

    /// <summary>实名认证。</summary>
    public const string RealName = "RealName";

    /// <summary>系统设置。</summary>
    public const string SystemSettings = "SystemSettings";

    /// <summary>用户管理。</summary>
    public const string UserManagement = "UserManagement";

    /// <summary>全部区域名称；顺序仅用于展示，鉴权登记与顺序无关。</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        OpenIdConnect,
        OrganizationManagement,
        Radius,
        RealName,
        SystemSettings,
        UserManagement,
    ];
}
