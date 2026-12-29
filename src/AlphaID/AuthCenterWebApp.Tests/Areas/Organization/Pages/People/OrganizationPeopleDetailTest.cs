using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using IntegrationTestUtilities.Helpers;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Organizational;
using System.Net;

namespace AuthCenterWebApp.Tests.Areas.Organization.Pages.People;

/// <summary>
/// 组织所有者在成员列表点击成员进入详情页，设置成员的称呼、部门与可见性；非所有者不可访问。
/// </summary>
[Collection(nameof(TestServerCollection))]
public class OrganizationPeopleDetailTest(AuthCenterWebAppFactory factory)
{
    private const string LiuBeiId = "d2480421-8a15-4292-8e8f-06985a1f645b"; // 蜀汉集团所有者
    private const string GuanYuId = "bf16436b-d15f-44b7-bd61-831eacee5063"; // 蜀汉集团普通成员，非所有者
    private const string ZhangFeiId = "c12c61e6-49a3-4f6d-8cea-7f039ec371a1"; // 蜀汉集团普通成员
    private const string ShuHanAnchor = "蜀汉集团";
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

    private static FormUrlEncodedContent CreateForm(string token, params (string Key, string Value)[] values)
    {
        Dictionary<string, string> fields = new() { ["__RequestVerificationToken"] = token };
        foreach ((string key, string value) in values)
            fields[key] = value;
        return new FormUrlEncodedContent(fields);
    }

    private async Task ResetMemberAsync(string memberId, string? title, string? department, MembershipVisibility visibility)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        IOrganizationStore store = scope.ServiceProvider.GetRequiredService<IOrganizationStore>();
        Organizational.Organization organization = await store.Organizations.Include(o => o.Members)
            .FirstAsync(o => o.Name == ShuHanAnchor, TestContext.Current.CancellationToken);
        OrganizationMember? member = organization.Members.FirstOrDefault(m => m.PersonId == memberId);
        if (member != null)
        {
            member.Title = title;
            member.Department = department;
            member.Visibility = visibility;
            await store.UpdateAsync(organization);
        }
    }

    [Fact]
    public async Task OwnerMemberListLinksToMemberDetailPage()
    {
        HttpClient ownerClient = CreateClient(LiuBeiId);
        HttpResponseMessage ownerPage = await ownerClient.GetAsync($"/Organization/{ShuHanAnchor}/People", TestContext.Current.CancellationToken);
        ownerPage.EnsureSuccessStatusCode();
        IHtmlDocument ownerDoc = await HtmlHelpers.GetDocumentAsync(ownerPage);

        IElement? memberLink = ownerDoc.QuerySelectorAll("a")
            .FirstOrDefault(a => a.TextContent.Trim() == "张飞"
                                 && (a.GetAttribute("href") ?? string.Empty).Contains("personId=" + ZhangFeiId, StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(memberLink);
        string href = memberLink!.GetAttribute("href") ?? string.Empty;
        Assert.Contains("/People/Detail", href, StringComparison.OrdinalIgnoreCase);

        // 非所有者成员列表保持只读，链接仍指向个人主页而非管理详情页。
        HttpClient memberClient = CreateClient(GuanYuId);
        HttpResponseMessage memberPage = await memberClient.GetAsync($"/Organization/{ShuHanAnchor}/People", TestContext.Current.CancellationToken);
        memberPage.EnsureSuccessStatusCode();
        IHtmlDocument memberDoc = await HtmlHelpers.GetDocumentAsync(memberPage);
        Assert.DoesNotContain(memberDoc.QuerySelectorAll("a"), a =>
            (a.GetAttribute("href") ?? string.Empty).Contains("/People/Detail", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(memberDoc.QuerySelectorAll("a"), a =>
            a.TextContent.Trim() == "张飞"
            && (a.GetAttribute("href") ?? string.Empty).Contains("/People/", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task OwnerCanEditMemberTitleDepartmentAndVisibility()
    {
        HttpClient client = CreateClient(LiuBeiId);
        string url = $"/Organization/{ShuHanAnchor}/People/Detail?personId={ZhangFeiId}&culture=zh-CN&ui-culture=zh-CN";
        try
        {
            HttpResponseMessage page = await client.GetAsync(url, TestContext.Current.CancellationToken);
            page.EnsureSuccessStatusCode();
            IHtmlDocument doc = await HtmlHelpers.GetDocumentAsync(page);

            string text = doc.Body?.TextContent ?? string.Empty;
            Assert.Contains("张飞", text);
            Assert.Equal("将军", doc.QuerySelector("input[name='Input.Title']")?.GetAttribute("value"));
            Assert.True(string.IsNullOrEmpty(doc.QuerySelector("input[name='Input.Department']")?.GetAttribute("value")));
            Assert.Equal("Private", doc.QuerySelector("select[name='Input.Visibility'] option[selected]")?.GetAttribute("value"));
            Assert.Equal(ZhangFeiId, doc.QuerySelector("input[name=personId]")?.GetAttribute("value"));

            string token = doc.QuerySelector("input[name=__RequestVerificationToken]")?.GetAttribute("value")
                           ?? throw new InvalidOperationException("未找到防伪令牌。");
            HttpResponseMessage save = await client.PostAsync(url,
                CreateForm(token,
                    ("personId", ZhangFeiId),
                    ("Input.Title", " 车骑将军 "),
                    ("Input.Department", " 巴西郡 "),
                    ("Input.Visibility", "Public")),
                TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, save.StatusCode);
            IHtmlDocument saveDoc = await HtmlHelpers.GetDocumentAsync(save);
            Assert.NotNull(saveDoc.QuerySelector(".alert-success"));
            Assert.Equal("车骑将军", saveDoc.QuerySelector("input[name='Input.Title']")?.GetAttribute("value"));
            Assert.Equal("巴西郡", saveDoc.QuerySelector("input[name='Input.Department']")?.GetAttribute("value"));
            Assert.Equal("Public", saveDoc.QuerySelector("select[name='Input.Visibility'] option[selected]")?.GetAttribute("value"));

            using IServiceScope scope = factory.Services.CreateScope();
            IOrganizationStore store = scope.ServiceProvider.GetRequiredService<IOrganizationStore>();
            Organizational.Organization organization = await store.Organizations.Include(o => o.Members)
                .FirstAsync(o => o.Name == ShuHanAnchor, TestContext.Current.CancellationToken);
            OrganizationMember member = organization.Members.First(m => m.PersonId == ZhangFeiId);
            Assert.Equal("车骑将军", member.Title);
            Assert.Equal("巴西郡", member.Department);
            Assert.Equal(MembershipVisibility.Public, member.Visibility);
            Assert.False(member.IsOwner);
        }
        finally
        {
            await ResetMemberAsync(ZhangFeiId, "将军", null, MembershipVisibility.Private);
        }
    }

    [Fact]
    public async Task NonOwnerCannotOpenOrModifyMemberDetail()
    {
        HttpClient client = CreateClient(GuanYuId);
        string url = $"/Organization/{ShuHanAnchor}/People/Detail?personId={ZhangFeiId}";

        HttpResponseMessage page = await client.GetAsync(url, TestContext.Current.CancellationToken);
        Assert.NotEqual(HttpStatusCode.OK, page.StatusCode);

        HttpResponseMessage loginPage = await client.GetAsync("/Account/Login", TestContext.Current.CancellationToken);
        loginPage.EnsureSuccessStatusCode();
        IHtmlDocument loginDoc = await HtmlHelpers.GetDocumentAsync(loginPage);
        string token = loginDoc.QuerySelector("input[name=__RequestVerificationToken]")?.GetAttribute("value")
                       ?? throw new InvalidOperationException("未找到防伪令牌。");

        HttpResponseMessage post = await client.PostAsync(url,
            CreateForm(token,
                ("personId", ZhangFeiId),
                ("Input.Title", "篡改"),
                ("Input.Department", "无"),
                ("Input.Visibility", "Public")),
            TestContext.Current.CancellationToken);
        Assert.NotEqual(HttpStatusCode.OK, post.StatusCode);

        using IServiceScope scope = factory.Services.CreateScope();
        IOrganizationStore store = scope.ServiceProvider.GetRequiredService<IOrganizationStore>();
        Organizational.Organization organization = await store.Organizations.Include(o => o.Members)
            .FirstAsync(o => o.Name == ShuHanAnchor, TestContext.Current.CancellationToken);
        OrganizationMember member = organization.Members.First(m => m.PersonId == ZhangFeiId);
        Assert.Equal("将军", member.Title);
        Assert.Null(member.Department);
        Assert.Equal(MembershipVisibility.Private, member.Visibility);
    }

    [Fact]
    public async Task OwnerGetsNotFoundForNonMemberPerson()
    {
        HttpClient client = CreateClient(LiuBeiId);
        HttpResponseMessage page = await client.GetAsync(
            $"/Organization/{ShuHanAnchor}/People/Detail?personId={GuanYuId}0000", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, page.StatusCode);
    }
}
