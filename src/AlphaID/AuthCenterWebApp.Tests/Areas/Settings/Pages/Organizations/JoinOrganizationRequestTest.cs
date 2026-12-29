using AlphaIdPlatform.JoinOrgRequesting;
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
/// 用户自助申请加入组织：申请校验、所有者收到待审批提示并审批。
/// </summary>
[Collection(nameof(TestServerCollection))]
public class JoinOrganizationRequestTest(AuthCenterWebAppFactory factory)
{
    private const string LiuBeiId = "d2480421-8a15-4292-8e8f-06985a1f645b"; // 蜀汉集团所有者，也是成员
    private const string CaoCaoId = "020d87bb-a337-457c-af6d-53bc2d355579"; // 非蜀汉集团成员
    private const string SunQuanId = "1ccfec51-9ad1-456c-8e1e-ce4839d2ca3d"; // 非蜀汉集团成员
    private const string GuanYuId = "bf16436b-d15f-44b7-bd61-831eacee5063"; // 蜀汉集团普通成员
    private const string ZhangFeiId = "c12c61e6-49a3-4f6d-8cea-7f039ec371a1"; // 蜀汉集团普通成员
    private const string ShuHanAnchor = "蜀汉集团";
    private const string ShuHanId = "a7be43af-8b49-450e-a600-90a8748e48a5";
    private const string RequestPage = "/Settings/Organizations/JoinRequests/Request";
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

    private async Task<JoinOrganizationRequest?> FindPendingRequestAsync(string userId, string organizationId)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        IJoinOrganizationRequestStore store = scope.ServiceProvider.GetRequiredService<IJoinOrganizationRequestStore>();
        return await store.Requests.Pending()
            .FirstOrDefaultAsync(r => r.UserId == userId && r.OrganizationId == organizationId, TestContext.Current.CancellationToken);
    }

    private async Task DeleteRequestAsync(int id)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        IJoinOrganizationRequestStore store = scope.ServiceProvider.GetRequiredService<IJoinOrganizationRequestStore>();
        JoinOrganizationRequest? request = await store.Requests
            .FirstOrDefaultAsync(r => r.Id == id, TestContext.Current.CancellationToken);
        if (request != null)
            await store.DeleteAsync(request);
    }

    [Fact]
    public async Task MemberCannotRequestJoinOwnOrganization()
    {
        HttpClient client = CreateClient(LiuBeiId);
        string url = RequestPage + ChineseQuery;
        string token = await GetAntiForgeryTokenAsync(client, url);

        HttpResponseMessage response = await client.PostAsync(url,
            CreateForm(token, ("OrganizationName", ShuHanAnchor)), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        IHtmlDocument doc = await HtmlHelpers.GetDocumentAsync(response);
        string validation = doc.QuerySelector(".field-validation-error")?.TextContent.Trim() ?? string.Empty;
        Assert.Contains("您已经是该组织的成员", validation);
        Assert.Null(await FindPendingRequestAsync(LiuBeiId, ShuHanId));
    }

    [Fact]
    public async Task RequestJoinCreatesPendingRequestAndRejectsDuplicate()
    {
        HttpClient client = CreateClient(CaoCaoId);
        string url = RequestPage + ChineseQuery;
        string token = await GetAntiForgeryTokenAsync(client, url);

        // 名称前后带空白也应能匹配到组织。
        HttpResponseMessage first = await client.PostAsync(url,
            CreateForm(token, ("OrganizationName", $"  {ShuHanAnchor}  ")), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Redirect, first.StatusCode);
        string location = first.Headers.Location?.ToString() ?? string.Empty;
        Assert.EndsWith("/Settings/Organizations", location);
        Assert.DoesNotContain("JoinRequests", location, StringComparison.OrdinalIgnoreCase);

        JoinOrganizationRequest? created = await FindPendingRequestAsync(CaoCaoId, ShuHanId);
        Assert.NotNull(created);
        try
        {
            HttpResponseMessage second = await client.PostAsync(url,
                CreateForm(token, ("OrganizationName", ShuHanAnchor)), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, second.StatusCode);
            IHtmlDocument doc = await HtmlHelpers.GetDocumentAsync(second);
            string validation = doc.QuerySelector(".field-validation-error")?.TextContent.Trim() ?? string.Empty;
            Assert.Contains("您已提交过加入该组织的申请", validation);

            using IServiceScope scope = factory.Services.CreateScope();
            IJoinOrganizationRequestStore store = scope.ServiceProvider.GetRequiredService<IJoinOrganizationRequestStore>();
            int count = await store.Requests.Pending()
                .CountAsync(r => r.UserId == CaoCaoId && r.OrganizationId == ShuHanId, TestContext.Current.CancellationToken);
            Assert.Equal(1, count);
        }
        finally
        {
            await DeleteRequestAsync(created.Id);
        }
    }

    [Fact]
    public async Task OwnerSeesPendingBadgeAndCanApproveRequest()
    {
        int requestId;
        using (IServiceScope scope = factory.Services.CreateScope())
        {
            IJoinOrganizationRequestStore store = scope.ServiceProvider.GetRequiredService<IJoinOrganizationRequestStore>();
            JoinOrganizationRequest request = new(SunQuanId, ShuHanAnchor, ShuHanId);
            await store.CreateAsync(request);
            requestId = request.Id;
        }

        try
        {
            HttpClient ownerClient = CreateClient(LiuBeiId);
            string organizationPath = $"/Organization/{Uri.EscapeDataString(ShuHanAnchor)}";

            // 组织人员页导航与设置页组织列表都应提示有待审批申请。
            HttpResponseMessage people = await ownerClient.GetAsync($"{organizationPath}/People", TestContext.Current.CancellationToken);
            people.EnsureSuccessStatusCode();
            IHtmlDocument peopleDoc = await HtmlHelpers.GetDocumentAsync(people);
            IElement? peoplePendingLink = peopleDoc.QuerySelectorAll("a").FirstOrDefault(a =>
                (a.GetAttribute("href") ?? string.Empty).Contains("/People/PendingRequests", StringComparison.OrdinalIgnoreCase));
            Assert.NotNull(peoplePendingLink);
            Assert.Contains(peoplePendingLink!.QuerySelectorAll(".badge"), b => b.TextContent.Trim() == "1");

            HttpResponseMessage settings = await ownerClient.GetAsync("/Settings/Organizations", TestContext.Current.CancellationToken);
            settings.EnsureSuccessStatusCode();
            IHtmlDocument settingsDoc = await HtmlHelpers.GetDocumentAsync(settings);
            Assert.Contains(settingsDoc.QuerySelectorAll("a"), a =>
                (a.GetAttribute("href") ?? string.Empty).Contains("/People/PendingRequests", StringComparison.OrdinalIgnoreCase)
                && a.TextContent.Trim() == "1");

            // 所有者批准后，申请人成为组织成员。
            string pendingUrl = $"{organizationPath}/People/PendingRequests";
            string token = await GetAntiForgeryTokenAsync(ownerClient, pendingUrl);
            HttpResponseMessage accept = await ownerClient.PostAsync(
                $"{pendingUrl}?handler=Accept&id={requestId}&accepted=true",
                CreateForm(token), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Redirect, accept.StatusCode);

            using IServiceScope scope = factory.Services.CreateScope();
            IOrganizationStore organizationStore = scope.ServiceProvider.GetRequiredService<IOrganizationStore>();
            Organizational.Organization organization = await organizationStore.Organizations
                .Include(o => o.Members)
                .FirstAsync(o => o.Id == ShuHanId, TestContext.Current.CancellationToken);
            Assert.Contains(organization.Members, m => m.PersonId == SunQuanId);

            IJoinOrganizationRequestStore requestStore = scope.ServiceProvider.GetRequiredService<IJoinOrganizationRequestStore>();
            JoinOrganizationRequest? audited = await requestStore.Requests
                .FirstOrDefaultAsync(r => r.Id == requestId, TestContext.Current.CancellationToken);
            Assert.True(audited?.IsAccepted);
        }
        finally
        {
            using IServiceScope scope = factory.Services.CreateScope();
            IOrganizationStore organizationStore = scope.ServiceProvider.GetRequiredService<IOrganizationStore>();
            Organizational.Organization organization = await organizationStore.Organizations
                .Include(o => o.Members)
                .FirstAsync(o => o.Id == ShuHanId, TestContext.Current.CancellationToken);
            OrganizationMember? member = organization.Members.FirstOrDefault(m => m.PersonId == SunQuanId);
            if (member != null)
            {
                organization.Members.Remove(member);
                await organizationStore.UpdateAsync(organization);
            }
            await DeleteRequestAsync(requestId);
        }
    }

    [Fact]
    public async Task FindOrganizationsSuggestsOnlyEligibleOrganizations()
    {
        // 曹操是北魏集团成员，不是蜀汉/东吴成员。
        HttpClient client = CreateClient(CaoCaoId);
        string[] names = await FindOrganizationsAsync(client, "集团");
        Assert.Contains("蜀汉集团", names);
        Assert.Contains("东吴集团", names);
        Assert.DoesNotContain("北魏集团", names);

        // 刘备已是蜀汉集团成员，不应再被推荐。
        HttpClient liuBeiClient = CreateClient(LiuBeiId);
        string[] liuBeiNames = await FindOrganizationsAsync(liuBeiClient, "蜀");
        Assert.DoesNotContain("蜀汉集团", liuBeiNames);

        // 已提交待审批申请的组织也不再推荐。
        int requestId;
        using (IServiceScope scope = factory.Services.CreateScope())
        {
            IJoinOrganizationRequestStore store = scope.ServiceProvider.GetRequiredService<IJoinOrganizationRequestStore>();
            JoinOrganizationRequest request = new(CaoCaoId, ShuHanAnchor, ShuHanId);
            await store.CreateAsync(request);
            requestId = request.Id;
        }
        try
        {
            string[] pendingNames = await FindOrganizationsAsync(client, "蜀汉");
            Assert.DoesNotContain("蜀汉集团", pendingNames);
        }
        finally
        {
            await DeleteRequestAsync(requestId);
        }

        // 空关键字不返回结果。
        string[] empty = await FindOrganizationsAsync(client, " ");
        Assert.Empty(empty);
    }

    private static async Task<string[]> FindOrganizationsAsync(HttpClient client, string term)
    {
        string url = $"{RequestPage}?handler=FindOrganizations&term={Uri.EscapeDataString(term)}";
        HttpResponseMessage response = await client.GetAsync(url, TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        string json = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return System.Text.Json.JsonSerializer.Deserialize<string[]>(json) ?? [];
    }

    [Fact]
    public async Task OrganizationsPageListsPendingRequestsAndAllowsCancel()
    {
        int requestId;
        using (IServiceScope scope = factory.Services.CreateScope())
        {
            IJoinOrganizationRequestStore store = scope.ServiceProvider.GetRequiredService<IJoinOrganizationRequestStore>();
            JoinOrganizationRequest request = new(CaoCaoId, ShuHanAnchor, ShuHanId);
            await store.CreateAsync(request);
            requestId = request.Id;
        }

        try
        {
            HttpClient client = CreateClient(CaoCaoId);
            HttpResponseMessage page = await client.GetAsync("/Settings/Organizations", TestContext.Current.CancellationToken);
            page.EnsureSuccessStatusCode();
            IHtmlDocument doc = await HtmlHelpers.GetDocumentAsync(page);

            Assert.NotNull(doc.QuerySelector("form[action*='handler=CancelRequest']"));
            Assert.Contains(doc.QuerySelectorAll("a"), a =>
                (a.GetAttribute("href") ?? string.Empty).Contains("/Organization/", StringComparison.OrdinalIgnoreCase)
                && a.TextContent.Trim() == ShuHanAnchor);
            IElement? cancelButton = doc.QuerySelector($"button[name=id][value='{requestId}']");
            Assert.NotNull(cancelButton);
            Assert.Contains("handler=CancelRequest", cancelButton!.Closest("form")?.GetAttribute("action") ?? string.Empty, StringComparison.OrdinalIgnoreCase);

            // “创建新的组织”按钮已弱化：次要按钮样式，不再是主按钮。
            IElement? newOrganizationLink = doc.QuerySelectorAll("a")
                .FirstOrDefault(a => (a.GetAttribute("href") ?? string.Empty).Contains("/Organizations/New", StringComparison.OrdinalIgnoreCase));
            Assert.NotNull(newOrganizationLink);
            Assert.Contains("btn-outline-secondary", newOrganizationLink!.ClassName ?? string.Empty);
            Assert.DoesNotContain("btn-primary", newOrganizationLink.ClassName ?? string.Empty);

            // 其他用户不能取消不属于自己的申请。
            HttpClient otherClient = CreateClient(LiuBeiId);
            string otherToken = await GetAntiForgeryTokenAsync(otherClient, "/Settings/Organizations");
            HttpResponseMessage forbiddenCancel = await otherClient.PostAsync(
                "/Settings/Organizations?handler=CancelRequest",
                CreateForm(otherToken, ("id", requestId.ToString())), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.NotFound, forbiddenCancel.StatusCode);
            Assert.NotNull(await FindPendingRequestAsync(CaoCaoId, ShuHanId));

            // 本人可以取消。
            string token = await GetAntiForgeryTokenAsync(client, "/Settings/Organizations");
            HttpResponseMessage cancel = await client.PostAsync(
                "/Settings/Organizations?handler=CancelRequest",
                CreateForm(token, ("id", requestId.ToString())), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Redirect, cancel.StatusCode);
            Assert.Null(await FindPendingRequestAsync(CaoCaoId, ShuHanId));
        }
        finally
        {
            await DeleteRequestAsync(requestId);
        }
    }

    [Fact]
    public async Task OwnerCannotLeaveOrganizationAndLeaveButtonHidden()
    {
        HttpClient ownerClient = CreateClient(LiuBeiId);
        HttpResponseMessage page = await ownerClient.GetAsync("/Settings/Organizations", TestContext.Current.CancellationToken);
        page.EnsureSuccessStatusCode();
        IHtmlDocument doc = await HtmlHelpers.GetDocumentAsync(page);
        Assert.DoesNotContain(doc.QuerySelectorAll("button"), b =>
            b.GetAttribute("name") == "organizationId" && b.GetAttribute("value") == ShuHanId);

        // 普通成员仍能离开组织。
        HttpClient memberClient = CreateClient(GuanYuId);
        HttpResponseMessage memberPage = await memberClient.GetAsync("/Settings/Organizations", TestContext.Current.CancellationToken);
        memberPage.EnsureSuccessStatusCode();
        IHtmlDocument memberDoc = await HtmlHelpers.GetDocumentAsync(memberPage);
        Assert.Contains(memberDoc.QuerySelectorAll("button"), b =>
            b.GetAttribute("name") == "organizationId" && b.GetAttribute("value") == ShuHanId);

        // 绕过界面直接提交离开请求也应被拒绝。
        string token = await GetAntiForgeryTokenAsync(ownerClient, "/Settings/Organizations");
        HttpResponseMessage leave = await ownerClient.PostAsync("/Settings/Organizations?handler=Leave",
            CreateForm(token, ("organizationId", ShuHanId)), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, leave.StatusCode);
        IHtmlDocument resultDoc = await HtmlHelpers.GetDocumentAsync(leave);
        Assert.Contains("组织所有者不能离开组织", resultDoc.Body?.TextContent ?? string.Empty);
        Assert.Null(resultDoc.QuerySelector(".alert-success"));

        using IServiceScope scope = factory.Services.CreateScope();
        IOrganizationStore organizationStore = scope.ServiceProvider.GetRequiredService<IOrganizationStore>();
        Organizational.Organization organization = await organizationStore.Organizations.Include(o => o.Members)
            .FirstAsync(o => o.Id == ShuHanId, TestContext.Current.CancellationToken);
        Assert.Contains(organization.Members, m => m.PersonId == LiuBeiId && m.IsOwner);
    }

    [Fact]
    public async Task MemberLeavingRefreshesOrganizationList()
    {
        HttpClient client = CreateClient(ZhangFeiId);
        string token = await GetAntiForgeryTokenAsync(client, "/Settings/Organizations");
        HttpResponseMessage leave = await client.PostAsync("/Settings/Organizations?handler=Leave",
            CreateForm(token, ("organizationId", ShuHanId)), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, leave.StatusCode);
        try
        {
            IHtmlDocument doc = await HtmlHelpers.GetDocumentAsync(leave);
            Assert.NotNull(doc.QuerySelector(".alert-success"));
            IElement? leaveForm = doc.QuerySelector("form[action*='handler=Leave']");
            Assert.NotNull(leaveForm);
            Assert.DoesNotContain(leaveForm!.QuerySelectorAll("a"), a =>
                (a.GetAttribute("href") ?? string.Empty).Contains("/Organization/", StringComparison.OrdinalIgnoreCase)
                && a.TextContent.Trim() == ShuHanAnchor);

            using IServiceScope scope = factory.Services.CreateScope();
            IOrganizationStore organizationStore = scope.ServiceProvider.GetRequiredService<IOrganizationStore>();
            Organizational.Organization organization = await organizationStore.Organizations.Include(o => o.Members)
                .FirstAsync(o => o.Id == ShuHanId, TestContext.Current.CancellationToken);
            Assert.DoesNotContain(organization.Members, m => m.PersonId == ZhangFeiId);
        }
        finally
        {
            using IServiceScope scope = factory.Services.CreateScope();
            IOrganizationStore organizationStore = scope.ServiceProvider.GetRequiredService<IOrganizationStore>();
            Organizational.Organization organization = await organizationStore.Organizations.Include(o => o.Members)
                .FirstAsync(o => o.Id == ShuHanId, TestContext.Current.CancellationToken);
            if (organization.Members.All(m => m.PersonId != ZhangFeiId))
            {
                organization.Members.Add(new OrganizationMember(ZhangFeiId, MembershipVisibility.Private) { Title = "将军" });
                await organizationStore.UpdateAsync(organization);
            }
        }
    }

    [Fact]
    public async Task PendingRequestsPageIsLocalizedAndRefuseAsksForConfirmation()
    {
        int requestId;
        using (IServiceScope scope = factory.Services.CreateScope())
        {
            IJoinOrganizationRequestStore store = scope.ServiceProvider.GetRequiredService<IJoinOrganizationRequestStore>();
            JoinOrganizationRequest request = new(CaoCaoId, ShuHanAnchor, ShuHanId);
            await store.CreateAsync(request);
            requestId = request.Id;
        }

        try
        {
            HttpClient ownerClient = CreateClient(LiuBeiId);
            string url = $"/Organization/{Uri.EscapeDataString(ShuHanAnchor)}/People/PendingRequests";

            HttpResponseMessage zhPage = await ownerClient.GetAsync(url + ChineseQuery, TestContext.Current.CancellationToken);
            zhPage.EnsureSuccessStatusCode();
            IHtmlDocument zhDoc = await HtmlHelpers.GetDocumentAsync(zhPage);
            string zhText = zhDoc.Body?.TextContent ?? string.Empty;
            Assert.Contains("待审批的申请", zhText);
            Assert.Contains("曹操", zhText);
            Assert.Contains("申请加入该组织", zhText);

            IElement? acceptButton = zhDoc.QuerySelectorAll("button").FirstOrDefault(b => b.TextContent.Trim() == "批准");
            Assert.NotNull(acceptButton);
            Assert.DoesNotContain("confirm(", acceptButton!.GetAttribute("onclick") ?? string.Empty);

            IElement? refuseButton = zhDoc.QuerySelectorAll("button").FirstOrDefault(b => b.TextContent.Trim() == "拒绝");
            Assert.NotNull(refuseButton);
            string refuseOnClick = refuseButton!.GetAttribute("onclick") ?? string.Empty;
            Assert.Contains("confirm(", refuseOnClick);
            Assert.Contains("确定拒绝该加入申请吗？", refuseOnClick);

            HttpResponseMessage enPage = await ownerClient.GetAsync(url + "?culture=en-US&ui-culture=en-US", TestContext.Current.CancellationToken);
            enPage.EnsureSuccessStatusCode();
            IHtmlDocument enDoc = await HtmlHelpers.GetDocumentAsync(enPage);
            string enText = enDoc.Body?.TextContent ?? string.Empty;
            Assert.Contains("Pending requests", enText);
            Assert.Contains(enDoc.QuerySelectorAll("button"), b => b.TextContent.Trim() == "Accept");
            Assert.Contains(enDoc.QuerySelectorAll("button"), b => b.TextContent.Trim() == "Refuse");
        }
        finally
        {
            await DeleteRequestAsync(requestId);
        }
    }

    [Fact]
    public async Task RequestPageIsLocalized()
    {
        HttpClient client = CreateClient(CaoCaoId);

        HttpResponseMessage zhPage = await client.GetAsync(RequestPage + ChineseQuery, TestContext.Current.CancellationToken);
        zhPage.EnsureSuccessStatusCode();
        IHtmlDocument zhDoc = await HtmlHelpers.GetDocumentAsync(zhPage);
        string zhText = zhDoc.Body?.TextContent ?? string.Empty;
        Assert.Contains("请求加入组织", zhText);
        Assert.Contains("组织名称", zhText);
        Assert.Contains(zhDoc.QuerySelectorAll("button"), b => b.TextContent.Trim() == "请求");

        HttpResponseMessage enPage = await client.GetAsync(RequestPage + "?culture=en-US&ui-culture=en-US", TestContext.Current.CancellationToken);
        enPage.EnsureSuccessStatusCode();
        IHtmlDocument enDoc = await HtmlHelpers.GetDocumentAsync(enPage);
        string enText = enDoc.Body?.TextContent ?? string.Empty;
        Assert.Contains("Request join organization", enText);
        Assert.Contains("Organization name", enText);
        Assert.Contains(enDoc.QuerySelectorAll("button"), b => b.TextContent.Trim() == "Request");
    }
}
