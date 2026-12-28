using AlphaIdPlatform.Identity;
using AlphaIdPlatform.Invitations;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using IntegrationTestUtilities.Helpers;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Organizational;
using System.Net;

namespace AuthCenterWebApp.Tests.Areas.Settings.Pages.Invitations;

/// <summary>
/// 收到的组织邀请：个人界面提示、处理页面（接受/拒绝）与权限。
/// </summary>
[Collection(nameof(TestServerCollection))]
public class InvitationTest(AuthCenterWebAppFactory factory)
{
    private const string CaoCaoId = "020d87bb-a337-457c-af6d-53bc2d355579"; // 非蜀汉集团成员
    private const string SunQuanId = "1ccfec51-9ad1-456c-8e1e-ce4839d2ca3d"; // 非蜀汉集团成员
    private const string ShuHanId = "a7be43af-8b49-450e-a600-90a8748e48a5";
    private const string InvitationsPage = "/Settings/Invitations";
    private const string ChineseQuery = "?culture=zh-CN&ui-culture=zh-CN";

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

    private static async Task<string> GetAntiForgeryTokenAsync(HttpClient client, string url)
    {
        HttpResponseMessage response = await client.GetAsync(url, TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        IHtmlDocument doc = await HtmlHelpers.GetDocumentAsync(response);
        return doc.QuerySelector("input[name=__RequestVerificationToken]")?.GetAttribute("value")
               ?? throw new InvalidOperationException("未找到防伪令牌。");
    }

    private static FormUrlEncodedContent CreateForm(string token, params (string Key, string Value)[] values)
    {
        Dictionary<string, string> fields = new() { ["__RequestVerificationToken"] = token };
        foreach ((string key, string value) in values)
            fields[key] = value;
        return new FormUrlEncodedContent(fields);
    }

    private async Task<int> CreateInvitationAsync(string inviteeId, string organizationId, string inviter)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        IOrganizationStore organizationStore = scope.ServiceProvider.GetRequiredService<IOrganizationStore>();
        UserManager<NaturalPerson> personManager = scope.ServiceProvider.GetRequiredService<UserManager<NaturalPerson>>();
        JoinOrganizationInvitationManager invitationManager = scope.ServiceProvider.GetRequiredService<JoinOrganizationInvitationManager>();
        IJoinOrganizationInvitationStore invitationStore = scope.ServiceProvider.GetRequiredService<IJoinOrganizationInvitationStore>();

        Organizational.Organization organization = await organizationStore.FindByIdAsync(organizationId)
            ?? throw new InvalidOperationException("未找到组织。");
        NaturalPerson person = await personManager.FindByIdAsync(inviteeId)
            ?? throw new InvalidOperationException("未找到用户。");
        OrganizationOperationResult result = await invitationManager.InviteMemberAsync(organization, person, inviter);
        Assert.True(result.Succeeded, string.Join(", ", result.Errors));
        JoinOrganizationInvitation invitation = await invitationStore.Invitations
            .Where(i => i.InviteeId == inviteeId && i.OrganizationId == organizationId && !i.Accepted.HasValue)
            .OrderByDescending(i => i.Id)
            .FirstAsync(TestContext.Current.CancellationToken);
        return invitation.Id;
    }

    private async Task CleanupAsync(int invitationId, string? addedMemberId = null)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        if (addedMemberId != null)
        {
            IOrganizationStore organizationStore = scope.ServiceProvider.GetRequiredService<IOrganizationStore>();
            Organizational.Organization organization = await organizationStore.Organizations.Include(o => o.Members)
                .FirstAsync(o => o.Id == ShuHanId, TestContext.Current.CancellationToken);
            OrganizationMember? member = organization.Members.FirstOrDefault(m => m.PersonId == addedMemberId);
            if (member != null)
            {
                organization.Members.Remove(member);
                await organizationStore.UpdateAsync(organization);
            }
        }
        IJoinOrganizationInvitationStore invitationStore = scope.ServiceProvider.GetRequiredService<IJoinOrganizationInvitationStore>();
        JoinOrganizationInvitation? invitation = await invitationStore.Invitations
            .FirstOrDefaultAsync(i => i.Id == invitationId, TestContext.Current.CancellationToken);
        if (invitation != null)
            await invitationStore.DeleteAsync(invitation);
    }

    [Fact]
    public async Task InviteeSeesInvitationOnPersonalPagesAndCanAccept()
    {
        int invitationId = await CreateInvitationAsync(CaoCaoId, ShuHanId, "刘备");
        try
        {
            HttpClient client = CreateClient(CaoCaoId);

            // 个人设置界面（侧边栏/用户菜单）显示待处理邀请提示，处理页列出邀请。
            HttpResponseMessage page = await client.GetAsync(InvitationsPage + ChineseQuery, TestContext.Current.CancellationToken);
            page.EnsureSuccessStatusCode();
            IHtmlDocument doc = await HtmlHelpers.GetDocumentAsync(page);
            string text = doc.Body?.TextContent ?? string.Empty;
            Assert.Contains("收到的邀请", text);
            Assert.Contains("刘备", text);
            Assert.Contains("蜀汉集团", text);
            Assert.Contains(doc.QuerySelectorAll("button"), b => b.TextContent.Trim() == "接受");
            Assert.Contains(doc.QuerySelectorAll("button"), b => b.TextContent.Trim() == "拒绝");
            Assert.Contains(doc.QuerySelectorAll("a"), a =>
                (a.GetAttribute("href") ?? string.Empty).Contains("/Settings/Invitations", StringComparison.OrdinalIgnoreCase)
                && a.QuerySelectorAll(".badge").Any(b => b.TextContent.Trim() == "1"));

            // 个人主页也显示邀请卡片，并链接到处理页。
            HttpResponseMessage profile = await client.GetAsync("/People/caocao" + ChineseQuery, TestContext.Current.CancellationToken);
            profile.EnsureSuccessStatusCode();
            IHtmlDocument profileDoc = await HtmlHelpers.GetDocumentAsync(profile);
            Assert.Contains("加入组织邀请", profileDoc.Body?.TextContent ?? string.Empty);
            Assert.Contains(profileDoc.QuerySelectorAll("a"), a =>
                (a.GetAttribute("href") ?? string.Empty).Contains("/Settings/Invitations", StringComparison.OrdinalIgnoreCase));
            // 个人主页顶部的用户菜单也显示待处理邀请数量提示。
            Assert.Contains(profileDoc.QuerySelectorAll("a"), a =>
                (a.GetAttribute("href") ?? string.Empty).Contains("/Settings/Invitations", StringComparison.OrdinalIgnoreCase)
                && a.QuerySelectorAll(".badge").Any(b => b.TextContent.Trim() == "1"));

            // 接受邀请（选择公开可见性）。
            string token = await GetAntiForgeryTokenAsync(client, InvitationsPage + ChineseQuery);
            HttpResponseMessage accept = await client.PostAsync(InvitationsPage + "?handler=Accept",
                CreateForm(token, ("id", invitationId.ToString()), ("visibility", "Public")), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, accept.StatusCode);
            IHtmlDocument acceptDoc = await HtmlHelpers.GetDocumentAsync(accept);
            Assert.NotNull(acceptDoc.QuerySelector(".alert-success"));

            using IServiceScope scope = factory.Services.CreateScope();
            IOrganizationStore organizationStore = scope.ServiceProvider.GetRequiredService<IOrganizationStore>();
            Organizational.Organization organization = await organizationStore.Organizations.Include(o => o.Members)
                .FirstAsync(o => o.Id == ShuHanId, TestContext.Current.CancellationToken);
            OrganizationMember? member = organization.Members.FirstOrDefault(m => m.PersonId == CaoCaoId);
            Assert.NotNull(member);
            Assert.Equal(MembershipVisibility.Public, member!.Visibility);

            IJoinOrganizationInvitationStore invitationStore = scope.ServiceProvider.GetRequiredService<IJoinOrganizationInvitationStore>();
            JoinOrganizationInvitation invitation = await invitationStore.Invitations
                .FirstAsync(i => i.Id == invitationId, TestContext.Current.CancellationToken);
            Assert.True(invitation.Accepted);
        }
        finally
        {
            await CleanupAsync(invitationId, CaoCaoId);
        }
    }

    [Fact]
    public async Task InviteeCanRefuseAndOtherUserCannotHandleInvitation()
    {
        int invitationId = await CreateInvitationAsync(SunQuanId, ShuHanId, "刘备");
        try
        {
            // 非被邀请人不能处理别人的邀请。
            HttpClient otherClient = CreateClient(CaoCaoId);
            string otherToken = await GetAntiForgeryTokenAsync(otherClient, "/Settings/Organizations");
            HttpResponseMessage forbidden = await otherClient.PostAsync(InvitationsPage + "?handler=Refuse",
                CreateForm(otherToken, ("id", invitationId.ToString())), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.NotFound, forbidden.StatusCode);

            // 被邀请人可以拒绝。
            HttpClient client = CreateClient(SunQuanId);
            string token = await GetAntiForgeryTokenAsync(client, InvitationsPage + ChineseQuery);
            HttpResponseMessage refuse = await client.PostAsync(InvitationsPage + "?handler=Refuse",
                CreateForm(token, ("id", invitationId.ToString())), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, refuse.StatusCode);
            IHtmlDocument doc = await HtmlHelpers.GetDocumentAsync(refuse);
            Assert.NotNull(doc.QuerySelector(".alert-success"));
            Assert.Contains("暂无待处理的邀请", doc.Body?.TextContent ?? string.Empty);

            using IServiceScope scope = factory.Services.CreateScope();
            IJoinOrganizationInvitationStore invitationStore = scope.ServiceProvider.GetRequiredService<IJoinOrganizationInvitationStore>();
            JoinOrganizationInvitation invitation = await invitationStore.Invitations
                .FirstAsync(i => i.Id == invitationId, TestContext.Current.CancellationToken);
            Assert.False(invitation.Accepted);

            IOrganizationStore organizationStore = scope.ServiceProvider.GetRequiredService<IOrganizationStore>();
            Organizational.Organization organization = await organizationStore.Organizations.Include(o => o.Members)
                .FirstAsync(o => o.Id == ShuHanId, TestContext.Current.CancellationToken);
            Assert.DoesNotContain(organization.Members, m => m.PersonId == SunQuanId);
        }
        finally
        {
            await CleanupAsync(invitationId);
        }
    }
}
