using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using IntegrationTestUtilities.Helpers;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Organizational;
using System.Net;

namespace AuthCenterWebApp.Tests.Areas.Settings.Pages.Organizations;

/// <summary>
/// 设置页组织列表进入详情页，并修改自己在该组织中的称呼、部门和可见性。
/// </summary>
[Collection(nameof(TestServerCollection))]
public class OrganizationDetailTest(AuthCenterWebAppFactory factory)
{
    private const string CaoCaoId = "020d87bb-a337-457c-af6d-53bc2d355579"; // 非蜀汉集团成员
    private const string ZhangFeiId = "c12c61e6-49a3-4f6d-8cea-7f039ec371a1"; // 蜀汉集团普通成员，Title=将军
    private const string ShuHanId = "a7be43af-8b49-450e-a600-90a8748e48a5";
    private const string ShuHanAnchor = "蜀汉集团";
    private const string ChineseQuery = "?culture=zh-CN&ui-culture=zh-CN";
    private const string DetailPage = "/Settings/Organizations/Detail";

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

    private async Task ResetMemberAsync(string memberId, string? title, string? department, MembershipVisibility visibility)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        IOrganizationStore store = scope.ServiceProvider.GetRequiredService<IOrganizationStore>();
        Organizational.Organization organization = await store.Organizations.Include(o => o.Members)
            .FirstAsync(o => o.Id == ShuHanId, TestContext.Current.CancellationToken);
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
    public async Task OrganizationListLinksToDetailPage()
    {
        HttpClient client = CreateClient(ZhangFeiId);
        HttpResponseMessage page = await client.GetAsync("/Settings/Organizations" + ChineseQuery, TestContext.Current.CancellationToken);
        page.EnsureSuccessStatusCode();
        IHtmlDocument doc = await HtmlHelpers.GetDocumentAsync(page);

        IElement? organizationLink = doc.QuerySelectorAll("a")
            .FirstOrDefault(a => a.TextContent.Trim() == ShuHanAnchor
                                 && (a.GetAttribute("href") ?? string.Empty).Contains("organizations", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(organizationLink);
        string href = organizationLink!.GetAttribute("href") ?? string.Empty;
        Assert.Contains("/Settings/Organizations/Detail", href, StringComparison.OrdinalIgnoreCase);
        Assert.Contains($"organizationId={ShuHanId}", href, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task MemberCanEditOwnTitleDepartmentAndVisibility()
    {
        HttpClient client = CreateClient(ZhangFeiId);
        string url = DetailPage + "?organizationId=" + ShuHanId + "&culture=zh-CN&ui-culture=zh-CN";
        try
        {
            // 列表项显示当前称呼与可见性；部门为空时不显示。
            HttpResponseMessage listPage = await client.GetAsync("/Settings/Organizations" + ChineseQuery, TestContext.Current.CancellationToken);
            listPage.EnsureSuccessStatusCode();
            IHtmlDocument listDoc = await HtmlHelpers.GetDocumentAsync(listPage);
            IElement? leaveForm = listDoc.QuerySelector("form[action*='handler=Leave']");
            Assert.NotNull(leaveForm);
            string listText = leaveForm!.TextContent;
            Assert.Contains("称呼: 将军", listText);
            Assert.Contains("私有", listText);
            Assert.DoesNotContain("部门:", listText);

            HttpResponseMessage page = await client.GetAsync(url, TestContext.Current.CancellationToken);
            page.EnsureSuccessStatusCode();
            IHtmlDocument doc = await HtmlHelpers.GetDocumentAsync(page);

            Assert.Contains(ShuHanAnchor, doc.Body?.TextContent ?? string.Empty);
            Assert.Equal("将军", doc.QuerySelector("input[name='Input.Title']")?.GetAttribute("value"));
            Assert.True(string.IsNullOrEmpty(doc.QuerySelector("input[name='Input.Department']")?.GetAttribute("value")));
            Assert.Equal("Private", doc.QuerySelector("select[name='Input.Visibility'] option[selected]")?.GetAttribute("value"));
            Assert.Equal(ShuHanId, doc.QuerySelector("input[name=organizationId]")?.GetAttribute("value"));

            string token = doc.QuerySelector("input[name=__RequestVerificationToken]")?.GetAttribute("value")
                           ?? throw new InvalidOperationException("未找到防伪令牌。");
            HttpResponseMessage save = await client.PostAsync(url,
                CreateForm(token,
                    ("organizationId", ShuHanId),
                    ("Input.Title", " 大将 "),
                    ("Input.Department", "成都军区"),
                    ("Input.Visibility", "Public")),
                TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, save.StatusCode);
            IHtmlDocument saveDoc = await HtmlHelpers.GetDocumentAsync(save);
            Assert.NotNull(saveDoc.QuerySelector(".alert-success"));
            Assert.Equal("大将", saveDoc.QuerySelector("input[name='Input.Title']")?.GetAttribute("value"));
            Assert.Equal("成都军区", saveDoc.QuerySelector("input[name='Input.Department']")?.GetAttribute("value"));
            Assert.Equal("Public", saveDoc.QuerySelector("select[name='Input.Visibility'] option[selected]")?.GetAttribute("value"));

            // 修改后列表项同步显示新的称呼、部门和可见性。
            HttpResponseMessage listPageAfterSave = await client.GetAsync("/Settings/Organizations" + ChineseQuery, TestContext.Current.CancellationToken);
            listPageAfterSave.EnsureSuccessStatusCode();
            IHtmlDocument listDocAfterSave = await HtmlHelpers.GetDocumentAsync(listPageAfterSave);
            IElement? leaveFormAfterSave = listDocAfterSave.QuerySelector("form[action*='handler=Leave']");
            Assert.NotNull(leaveFormAfterSave);
            string listTextAfterSave = leaveFormAfterSave!.TextContent;
            Assert.Contains("称呼: 大将", listTextAfterSave);
            Assert.Contains("部门: 成都军区", listTextAfterSave);
            Assert.Contains("公开", listTextAfterSave);

            using IServiceScope scope = factory.Services.CreateScope();
            IOrganizationStore store = scope.ServiceProvider.GetRequiredService<IOrganizationStore>();
            Organizational.Organization organization = await store.Organizations.Include(o => o.Members)
                .FirstAsync(o => o.Id == ShuHanId, TestContext.Current.CancellationToken);
            OrganizationMember member = organization.Members.First(m => m.PersonId == ZhangFeiId);
            Assert.Equal("大将", member.Title);
            Assert.Equal("成都军区", member.Department);
            Assert.Equal(MembershipVisibility.Public, member.Visibility);
            Assert.False(member.IsOwner);
        }
        finally
        {
            await ResetMemberAsync(ZhangFeiId, "将军", null, MembershipVisibility.Private);
        }
    }

    [Fact]
    public async Task NonMemberCannotOpenOrModifyOtherOrganizationDetail()
    {
        HttpClient client = CreateClient(CaoCaoId);
        string url = DetailPage + "?organizationId=" + ShuHanId;

        HttpResponseMessage page = await client.GetAsync(url, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, page.StatusCode);

        string token = await GetAntiForgeryTokenAsync(client, "/Settings/Organizations");
        HttpResponseMessage post = await client.PostAsync(url,
            CreateForm(token,
                ("organizationId", ShuHanId),
                ("Input.Title", "入侵者"),
                ("Input.Department", "无"),
                ("Input.Visibility", "Public")),
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, post.StatusCode);

        using IServiceScope scope = factory.Services.CreateScope();
        IOrganizationStore store = scope.ServiceProvider.GetRequiredService<IOrganizationStore>();
        Organizational.Organization organization = await store.Organizations.Include(o => o.Members)
            .FirstAsync(o => o.Id == ShuHanId, TestContext.Current.CancellationToken);
        Assert.DoesNotContain(organization.Members, m => m.PersonId == CaoCaoId);
        Assert.Equal("将军", organization.Members.First(m => m.PersonId == ZhangFeiId).Title);
    }
}
