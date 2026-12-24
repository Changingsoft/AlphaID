using AngleSharp.Html.Dom;
using IntegrationTestUtilities.Helpers;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using AlphaIdPlatform.Admin;
using AuthCenterWebApp.Services;
using Organizational;
using System.Net;
using System.Net.Http.Headers;

namespace AuthCenterWebApp.Tests.Areas.Organization.Pages.People;

/// <summary>
/// 组织成员列表页权限：只有组织的所有者或系统管理员可以管理成员，其他用户只能只读查看。
/// </summary>
[Collection(nameof(TestServerCollection))]
public class OrganizationPeoplePermissionTest(AuthCenterWebAppFactory factory)
{
    private const string LiuBeiId = "d2480421-8a15-4292-8e8f-06985a1f645b"; // 蜀汉集团所有者 + Administrators
    private const string GuanYuId = "bf16436b-d15f-44b7-bd61-831eacee5063"; // 蜀汉集团普通成员，非所有者、非管理员
    private const string ZhangFeiId = "c12c61e6-49a3-4f6d-8cea-7f039ec371a1"; // 蜀汉集团普通成员
    private const string ShuHanAnchor = "蜀汉集团";
    private const string DongWuAnchor = "东吴集团";

    private HttpClient CreateClient(string? subjectId = null, bool allowAutoRedirect = false)
    {
        HttpClient client = factory.CreateAuthenticatedClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = allowAutoRedirect
        });
        if (subjectId != null)
            client.DefaultRequestHeaders.Add("X-Test-Subject", subjectId);
        return client;
    }

    [Fact]
    public async Task NonOwnerMemberOnlySeesReadOnlyMemberList()
    {
        HttpClient client = CreateClient(GuanYuId);

        HttpResponseMessage response = await client.GetAsync($"/Organization/{ShuHanAnchor}/People", TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        IHtmlDocument doc = await HtmlHelpers.GetDocumentAsync(response);

        // 普通成员可以看到其他成员（成员级可见性），但页面不渲染任何管理控件。
        string html = doc.DocumentElement.OuterHtml;
        Assert.Contains("关羽", html);
        Assert.Contains("汉寿亭侯", html);
        Assert.Contains("张飞", html);
        Assert.Empty(doc.QuerySelectorAll("input[type=checkbox]"));
        Assert.Null(doc.GetElementById("member_select_all"));
        Assert.DoesNotContain(doc.QuerySelectorAll("button"), b => b.TextContent.Trim() is "Leave" or "Set owner" or "Unset owner");
        Assert.DoesNotContain(doc.QuerySelectorAll("a"), a => (a.GetAttribute("href") ?? string.Empty).Contains("/People/Invite", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(doc.QuerySelectorAll("button"), b => (b.GetAttribute("formaction") ?? string.Empty).Contains("handler=", StringComparison.OrdinalIgnoreCase));

        // 只读成员列表仍可正常看到“成员”导航，但看不到管理员专属的“加入申请/邀请”。
        Assert.DoesNotContain(doc.QuerySelectorAll("a"), a =>
            (a.GetAttribute("href") ?? string.Empty).Contains("/People/Invitations", StringComparison.OrdinalIgnoreCase)
            || (a.GetAttribute("href") ?? string.Empty).Contains("/People/PendingRequests", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task OwnerSeesManagementControls()
    {
        HttpClient client = CreateClient();
        HttpResponseMessage response = await client.GetAsync($"/Organization/{ShuHanAnchor}/People", TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        IHtmlDocument doc = await HtmlHelpers.GetDocumentAsync(response);

        Assert.NotEmpty(doc.QuerySelectorAll("input[type=checkbox]"));
        Assert.NotNull(doc.GetElementById("member_select_all"));
        Assert.Contains(doc.QuerySelectorAll("a"), a => (a.GetAttribute("href") ?? string.Empty).Contains("/People/Invite", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(doc.QuerySelectorAll("button"), b => (b.GetAttribute("formaction") ?? string.Empty).Contains("handler=SetOwner", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(doc.QuerySelectorAll("button"), b => (b.GetAttribute("formaction") ?? string.Empty).Contains("handler=Leave", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task AdministratorCanManageOrganizationTheyDoNotOwn()
    {
        HttpClient client = CreateClient(); // 刘备：不是东吴集团成员，但属于 Administrators 角色。
        HttpResponseMessage response = await client.GetAsync($"/Organization/{DongWuAnchor}/People", TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        IHtmlDocument doc = await HtmlHelpers.GetDocumentAsync(response);

        Assert.Contains(doc.QuerySelectorAll("a"), a => (a.GetAttribute("href") ?? string.Empty).Contains("/People/Invite", StringComparison.OrdinalIgnoreCase));

        HttpResponseMessage invitePage = await client.GetAsync($"/Organization/{DongWuAnchor}/People/Invite", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, invitePage.StatusCode);

        // 管理员也能访问仅限管理人员的子页面，并使用人员搜索。
        HttpResponseMessage pendingPage = await client.GetAsync($"/Organization/{DongWuAnchor}/People/PendingRequests", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, pendingPage.StatusCode);
        HttpResponseMessage invitationsPage = await client.GetAsync($"/Organization/{DongWuAnchor}/People/Invitations", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, invitationsPage.StatusCode);
        HttpResponseMessage findPerson = await client.GetAsync($"/Organization/{DongWuAnchor}/People/Invite?handler=FindPerson&term=liu", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, findPerson.StatusCode);
        Assert.Contains("liubei", await findPerson.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("Invite")]
    [InlineData("Invitations")]
    [InlineData("PendingRequests")]
    public async Task NonManagerCannotOpenManagementPages(string page)
    {
        HttpClient client = CreateClient(GuanYuId);
        HttpResponseMessage response = await client.GetAsync($"/Organization/{ShuHanAnchor}/People/{page}", TestContext.Current.CancellationToken);

        Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task NonManagerCannotMutateMembers()
    {
        HttpClient client = CreateClient(GuanYuId);

        // 从登录页取得防伪令牌（与当前会话绑定）。
        HttpResponseMessage loginPage = await client.GetAsync("/Account/Login", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, loginPage.StatusCode);
        IHtmlDocument loginDoc = await HtmlHelpers.GetDocumentAsync(loginPage);
        string token = loginDoc.QuerySelector("input[name=__RequestVerificationToken]")?.GetAttribute("value")
                       ?? throw new InvalidOperationException("未找到防伪令牌。");

        async Task<HttpResponseMessage> PostAsync(string handler, string personId)
        {
            var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["personId"] = personId,
                ["__RequestVerificationToken"] = token
            });
            return await client.PostAsync($"/Organization/{ShuHanAnchor}/People?handler={handler}", form, TestContext.Current.CancellationToken);
        }

        HttpResponseMessage setOwner = await PostAsync("SetOwner", GuanYuId);
        Assert.NotEqual(HttpStatusCode.OK, setOwner.StatusCode);
        HttpResponseMessage leave = await PostAsync("Leave", ZhangFeiId);
        Assert.NotEqual(HttpStatusCode.OK, leave.StatusCode);
        HttpResponseMessage unsetOwner = await PostAsync("UnsetOwner", LiuBeiId);
        Assert.NotEqual(HttpStatusCode.OK, unsetOwner.StatusCode);

        using IServiceScope scope = factory.Services.CreateScope();
        IOrganizationStore store = scope.ServiceProvider.GetRequiredService<IOrganizationStore>();
        Organizational.Organization organization = await store.Organizations.Include(o => o.Members)
            .FirstAsync(o => o.Name == ShuHanAnchor, TestContext.Current.CancellationToken);

        OrganizationMember guanYu = organization.Members.First(m => m.PersonId == GuanYuId);
        Assert.False(guanYu.IsOwner);
        Assert.Contains(organization.Members, m => m.PersonId == ZhangFeiId);
        Assert.True(organization.Members.First(m => m.PersonId == LiuBeiId).IsOwner);
    }

    [Fact]
    public async Task AdministratorWhoIsNotOwnerCannotRemoveMembers()
    {
        // 临时把普通成员关羽提升为系统管理员：他仍然不是蜀汉集团的所有者。
        using (IServiceScope roleScope = factory.Services.CreateScope())
        {
            UserInRoleManager roleManager = roleScope.ServiceProvider.GetRequiredService<UserInRoleManager>();
            await roleManager.AddRole(GuanYuId, OrganizationAccessService.AdministratorRoleName);
        }

        try
        {
            HttpClient client = CreateClient(GuanYuId);

            // 管理员仍可管理成员（列表显示管理控件），但“移出成员”只属于所有者。
            HttpResponseMessage page = await client.GetAsync($"/Organization/{ShuHanAnchor}/People", TestContext.Current.CancellationToken);
            page.EnsureSuccessStatusCode();
            IHtmlDocument doc = await HtmlHelpers.GetDocumentAsync(page);
            Assert.NotEmpty(doc.QuerySelectorAll("input[type=checkbox]"));
            Assert.Contains(doc.QuerySelectorAll("a"), a => (a.GetAttribute("href") ?? string.Empty).Contains("/People/Invite", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(doc.QuerySelectorAll("button"), b => (b.GetAttribute("formaction") ?? string.Empty).Contains("handler=Leave", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(doc.QuerySelectorAll("button"), b => b.TextContent.Trim() == "Leave");

            HttpResponseMessage loginPage = await client.GetAsync("/Account/Login", TestContext.Current.CancellationToken);
            IHtmlDocument loginDoc = await HtmlHelpers.GetDocumentAsync(loginPage);
            string token = loginDoc.QuerySelector("input[name=__RequestVerificationToken]")?.GetAttribute("value")
                           ?? throw new InvalidOperationException("未找到防伪令牌。");

            var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["personId"] = ZhangFeiId,
                ["__RequestVerificationToken"] = token
            });
            HttpResponseMessage leave = await client.PostAsync($"/Organization/{ShuHanAnchor}/People?handler=Leave", form, TestContext.Current.CancellationToken);
            Assert.NotEqual(HttpStatusCode.OK, leave.StatusCode);

            using IServiceScope checkScope = factory.Services.CreateScope();
            IOrganizationStore store = checkScope.ServiceProvider.GetRequiredService<IOrganizationStore>();
            Organizational.Organization organization = await store.Organizations.Include(o => o.Members)
                .FirstAsync(o => o.Name == ShuHanAnchor, TestContext.Current.CancellationToken);
            Assert.Contains(organization.Members, m => m.PersonId == ZhangFeiId);
        }
        finally
        {
            using IServiceScope roleScope = factory.Services.CreateScope();
            UserInRoleManager roleManager = roleScope.ServiceProvider.GetRequiredService<UserInRoleManager>();
            await roleManager.RemoveRole(GuanYuId, OrganizationAccessService.AdministratorRoleName);
        }
    }
}
