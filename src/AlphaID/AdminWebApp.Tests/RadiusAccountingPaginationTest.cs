using AlphaId.EntityFramework;
using AlphaId.Radius;
using AlphaId.Radius.Accounting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System.Net;

namespace AdminWebApp.Tests;

/// <summary>
/// RADIUS 计费日志（Accounting）分页测试。
/// </summary>
[Collection(nameof(TestServerCollection))]
public class RadiusAccountingPaginationTest(AdminWebAppFactory factory)
{
    private const string Marker = "acct-pagination-test";

    [Fact]
    public async Task SecondPageShowsRemainingRowsAndKeepsFilters()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await SeedSessionsAsync(25, ct);
        try
        {
            HttpClient client = factory.CreateAuthenticatedClient();
            LinkGenerator links = factory.Services.GetRequiredService<LinkGenerator>();
            string baseUrl = links.GetPathByPage("/Accounting/Index", values: new { area = "Radius" })!;
            Assert.False(string.IsNullOrWhiteSpace(baseUrl));

            string page1 = await client.GetStringAsync(
                $"{baseUrl}?username={Marker}&statustype=Start&from=2020-01-01T00:00:00&to=2030-01-01T00:00:00&pagenumber=1", ct);
            Assert.Contains("acct-pagination-024", page1, StringComparison.Ordinal);
            Assert.DoesNotContain("acct-pagination-004", page1, StringComparison.Ordinal);
            string decodedWithFilters = Uri.UnescapeDataString(WebUtility.HtmlDecode(page1));
            Assert.Contains("pagenumber=2", decodedWithFilters, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("statustype=Start", decodedWithFilters, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("from=2020-01-01T00:00:00", decodedWithFilters, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("to=2030-01-01T00:00:00", decodedWithFilters, StringComparison.OrdinalIgnoreCase);

            string decoded = WebUtility.HtmlDecode(page1);
            System.Text.RegularExpressions.Match page2Link = System.Text.RegularExpressions.Regex.Match(
                decoded, "href=\"([^\"]*pagenumber=2[^\"]*)\"", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            Assert.True(page2Link.Success, "未找到第 2 页链接：" + page1);
            string href = page2Link.Groups[1].Value;
            using HttpResponseMessage page2Response = await client.GetAsync(href, ct);
            string page2 = await page2Response.Content.ReadAsStringAsync(ct);
            Assert.True(page2Response.IsSuccessStatusCode, $"翻页链接 {href} 返回 {(int)page2Response.StatusCode}");
            Assert.Contains("acct-pagination-004", page2, StringComparison.Ordinal);
            Assert.DoesNotContain("acct-pagination-024", page2, StringComparison.Ordinal);
        }
        finally
        {
            await CleanupAsync(ct);
        }
    }

    [Fact]
    public async Task OutOfRangePageIsClampedToLastPage()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await SeedSessionsAsync(25, ct);
        try
        {
            HttpClient client = factory.CreateAuthenticatedClient();
            LinkGenerator links = factory.Services.GetRequiredService<LinkGenerator>();
            string baseUrl = links.GetPathByPage("/Accounting/Index", values: new { area = "Radius" })!;

            string html = await client.GetStringAsync($"{baseUrl}?username={Marker}&pagenumber=999", ct);
            Assert.Contains("acct-pagination-004", html, StringComparison.Ordinal);
            Assert.DoesNotContain("acct-pagination-024", html, StringComparison.Ordinal);
            Assert.Contains("<li class=\"page-item active\"><span class=\"page-link\">2</span></li>", html, StringComparison.Ordinal);
        }
        finally
        {
            await CleanupAsync(ct);
        }
    }

    [Fact]
    public async Task ManyPagesAreRenderedAsWindowWithEllipsis()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await SeedSessionsAsync(120, ct);
        try
        {
            HttpClient client = factory.CreateAuthenticatedClient();
            LinkGenerator links = factory.Services.GetRequiredService<LinkGenerator>();
            string baseUrl = links.GetPathByPage("/Accounting/Index", values: new { area = "Radius" })!;

            string page1 = WebUtility.HtmlDecode(await client.GetStringAsync($"{baseUrl}?username={Marker}", ct));
            Assert.Contains("pagenumber=2", page1, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("pagenumber=6", page1, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("pagenumber=4", page1, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("pagenumber=5", page1, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("…", page1, StringComparison.Ordinal);

            string page6 = WebUtility.HtmlDecode(await client.GetStringAsync($"{baseUrl}?username={Marker}&pagenumber=6", ct));
            Assert.Contains("pagenumber=5", page6, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("pagenumber=1", page6, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("pagenumber=2", page6, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("pagenumber=3", page6, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            await CleanupAsync(ct);
        }
    }

    private async Task SeedSessionsAsync(int count, CancellationToken ct)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        RadiusDbContext db = scope.ServiceProvider.GetRequiredService<RadiusDbContext>();
        List<AccountingSession> sessions = [];
        for (int i = 0; i < count; i++)
        {
            List<RadiusAttribute> attributes =
            [
                new(RadiusAttributeType.AcctStatusType, [(byte)AccountingStatusType.Start]),
                new(RadiusAttributeType.AcctSessionId, $"acct-pagination-{i:D3}"),
                new(RadiusAttributeType.UserName, Marker),
                new(RadiusAttributeType.CallingStationId, "AA-BB-CC-DD-EE-FF"),
            ];
            RadiusAccountingRequest request = RadiusAccountingRequest.Parse(
                new RadiusPacket(RadiusCode.AccountingRequest, 1, new byte[16], attributes));
            sessions.Add(new AccountingSession(request, IPAddress.Parse("10.0.0.1")));
        }
        db.AccountingSessions.AddRange(sessions);
        await db.SaveChangesAsync(ct);
    }

    private async Task CleanupAsync(CancellationToken ct)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        RadiusDbContext db = scope.ServiceProvider.GetRequiredService<RadiusDbContext>();
        await db.AccountingSessions.Where(s => s.UserName == Marker).ExecuteDeleteAsync(ct);
    }
}
