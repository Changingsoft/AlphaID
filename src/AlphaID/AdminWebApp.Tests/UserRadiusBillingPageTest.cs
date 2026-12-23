using AlphaId.EntityFramework;
using AlphaId.Radius;
using AlphaId.Radius.Accounting;
using AlphaId.Radius.Quota;
using AlphaIdPlatform.Identity;
using IdSubjects;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Text.RegularExpressions;

namespace AdminWebApp.Tests;

/// <summary>
/// 守卫测试：用户详情 - RADIUS 计费页可以查看期用量并保存/移除该用户的配额策略。
/// </summary>
[Collection(nameof(TestServerCollection))]
public class UserRadiusBillingPageTest(AdminWebAppFactory factory)
{
    private static readonly Regex TokenPattern =
        new("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"", RegexOptions.Compiled);

    [Fact]
    public async Task SavingQuotaPolicyFromUserDetailPersistsPolicyAndShowsSuccess()
    {
        string personId = await CreatePersonAsync();
        try
        {
            HttpClient client = factory.CreateAuthenticatedClient(new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false
            });
            string pageUrl = $"/UserManagement/Detail/{personId}/Radius";

            // 先取表单页拿防伪令牌（同时让测试客户端拿到防伪 Cookie）。
            string html = await client.GetStringAsync(pageUrl, TestContext.Current.CancellationToken);
            Match token = TokenPattern.Match(html);
            Assert.True(token.Success, "计费页未渲染防伪令牌。");

            var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = token.Groups[1].Value,
                ["Input.Enabled"] = "true",
                ["Input.UplinkQuotaBytes"] = "1048576",
                ["Input.DownlinkQuotaBytes"] = "2097152",
                ["Input.Action"] = ((int)QuotaAction.Throttle).ToString(),
                ["Input.MaxConcurrentTerminals"] = "2",
                ["Input.ThrottleFilterId"] = "quota-throttle",
            });

            HttpResponseMessage response = await client.PostAsync(pageUrl, form, TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            string location = response.Headers.Location!.ToString();
            Assert.Contains(personId, location, StringComparison.Ordinal);
            Assert.EndsWith($"/Detail/{personId}/Radius", location, StringComparison.OrdinalIgnoreCase);

            using (IServiceScope scope = factory.Services.CreateScope())
            {
                RadiusDbContext db = scope.ServiceProvider.GetRequiredService<RadiusDbContext>();
                RadiusQuotaPolicy? policy = await db.RadiusQuotaPolicies
                    .AsNoTracking()
                    .FirstOrDefaultAsync(p => p.SubjectId == personId, TestContext.Current.CancellationToken);

                Assert.NotNull(policy);
                Assert.True(policy!.Enabled);
                Assert.Equal(1048576, policy.UplinkQuotaBytes);
                Assert.Equal(2097152, policy.DownlinkQuotaBytes);
                Assert.Equal(QuotaAction.Throttle, policy.Action);
                Assert.Equal(2, policy.MaxConcurrentTerminals);
                Assert.Equal("quota-throttle", policy.ThrottleFilterId);
            }

            // 保存后重定向页应当出现成功提示。
            string savedHtml = await client.GetStringAsync(pageUrl, TestContext.Current.CancellationToken);
            Assert.Contains("alert alert-success", savedHtml, StringComparison.Ordinal);
        }
        finally
        {
            await CleanupAsync(personId);
        }
    }

    [Fact]
    public async Task RemovingQuotaPolicyFromUserDetailDeletesPolicy()
    {
        string personId = await CreatePersonAsync();
        try
        {
            using (IServiceScope scope = factory.Services.CreateScope())
            {
                RadiusDbContext db = scope.ServiceProvider.GetRequiredService<RadiusDbContext>();
                db.RadiusQuotaPolicies.Add(new RadiusQuotaPolicy(personId) { UplinkQuotaBytes = 100 });
                await db.SaveChangesAsync(TestContext.Current.CancellationToken);
            }

            HttpClient client = factory.CreateAuthenticatedClient(new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false
            });
            string pageUrl = $"/UserManagement/Detail/{personId}/Radius";

            string html = await client.GetStringAsync(pageUrl, TestContext.Current.CancellationToken);
            Match token = TokenPattern.Match(html);
            Assert.True(token.Success, "计费页未渲染防伪令牌。");

            var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = token.Groups[1].Value,
            });

            HttpResponseMessage response = await client.PostAsync(
                $"{pageUrl}?handler=Remove", form, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);

            using (IServiceScope scope = factory.Services.CreateScope())
            {
                RadiusDbContext db = scope.ServiceProvider.GetRequiredService<RadiusDbContext>();
                bool exists = await db.RadiusQuotaPolicies
                    .AnyAsync(p => p.SubjectId == personId, TestContext.Current.CancellationToken);
                Assert.False(exists);
            }
        }
        finally
        {
            await CleanupAsync(personId);
        }
    }

    [Fact]
    public async Task UserDetailRadiusPage_DisplaysUsageWithAdaptiveByteUnits()
    {
        string personId = await CreatePersonAsync();
        try
        {
            using (IServiceScope scope = factory.Services.CreateScope())
            {
                RadiusDbContext db = scope.ServiceProvider.GetRequiredService<RadiusDbContext>();
                // 上行 1.5 MB、下行 1 kB。
                db.RadiusSessions.Add(CreateSession(personId, inputOctets: 1572864, outputOctets: 1024));
                await db.SaveChangesAsync(TestContext.Current.CancellationToken);
            }

            HttpClient client = factory.CreateAuthenticatedClient();
            string html = await client.GetStringAsync($"/UserManagement/Detail/{personId}/Radius", TestContext.Current.CancellationToken);

            // 用量汇总与在线终端列表均通过 ByteSize DisplayTemplate 渲染。
            Assert.Contains("1.5 MB", html, StringComparison.Ordinal);
            Assert.Contains(">1 kB<", html, StringComparison.Ordinal);
            Assert.Contains("title=\"1,572,864 B\"", html, StringComparison.Ordinal);
        }
        finally
        {
            await CleanupAsync(personId);
        }
    }

    [Fact]
    public async Task UserDetailRadiusPage_DisplaysDurationWithAdaptiveUnits()
    {
        string personId = await CreatePersonAsync();
        try
        {
            using (IServiceScope scope = factory.Services.CreateScope())
            {
                RadiusDbContext db = scope.ServiceProvider.GetRequiredService<RadiusDbContext>();
                // 会话时长 3661 秒（1 小时 1 分）。
                db.RadiusSessions.Add(CreateSession(personId, inputOctets: 0, outputOctets: 0, sessionTime: 3661));
                await db.SaveChangesAsync(TestContext.Current.CancellationToken);
            }

            HttpClient client = factory.CreateAuthenticatedClient();
            string html = await client.GetStringAsync($"/UserManagement/Detail/{personId}/Radius", TestContext.Current.CancellationToken);

            // 时长通过 Duration DisplayTemplate 渲染为人类可读文本，title 保留精确秒数
            // （Razor 会对非 ASCII 文本做 HTML 实体编码，断言前先解码）。
            string decoded = WebUtility.HtmlDecode(html);
            Assert.Contains(">1 小时 1 分<", decoded, StringComparison.Ordinal);
            Assert.Contains("title=\"3,661 秒\"", decoded, StringComparison.Ordinal);
        }
        finally
        {
            await CleanupAsync(personId);
        }
    }

    private static RadiusSession CreateSession(string subjectId, long inputOctets, long outputOctets, long sessionTime = 0)
    {
        var attributes = new List<RadiusAttribute>
        {
            new(RadiusAttributeType.AcctStatusType, [(byte)AccountingStatusType.Start]),
            new(RadiusAttributeType.AcctSessionId, "sess-" + Guid.NewGuid().ToString("N")[..8]),
            new(RadiusAttributeType.UserName, "liubei"),
            new(RadiusAttributeType.CallingStationId, "AA-BB-CC-DD-EE-01"),
            new(RadiusAttributeType.AcctInputOctets, UInt32Bytes((uint)inputOctets)),
            new(RadiusAttributeType.AcctOutputOctets, UInt32Bytes((uint)outputOctets)),
        };
        if (sessionTime > 0)
            attributes.Add(new RadiusAttribute(RadiusAttributeType.AcctSessionTime, UInt32Bytes((uint)sessionTime)));
        RadiusAccountingRequest request = RadiusAccountingRequest.Parse(
            new RadiusPacket(RadiusCode.AccountingRequest, 1, new byte[16], attributes));
        string periodKey = BillingPeriod.GetPeriodKey(DateTimeOffset.UtcNow, BillingPeriod.ResolveTimeZone(null));
        return new RadiusSession(0, request, IPAddress.Parse("10.200.8.189"), subjectId, DateTimeOffset.UtcNow, periodKey);
    }

    private static byte[] UInt32Bytes(uint value)
        => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

    private async Task<string> CreatePersonAsync()
    {
        using IServiceScope scope = factory.Services.CreateScope();
        ApplicationUserManager<NaturalPerson> userManager = scope.ServiceProvider.GetRequiredService<ApplicationUserManager<NaturalPerson>>();
        string userName = "radius-billing-" + Guid.NewGuid().ToString("N")[..8];
        var person = new NaturalPerson(userName);
        IdentityResult result = await userManager.CreateAsync(person);
        Assert.True(result.Succeeded);
        return person.Id;
    }

    private async Task CleanupAsync(string personId)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        RadiusDbContext db = scope.ServiceProvider.GetRequiredService<RadiusDbContext>();
        List<RadiusSession> sessions = await db.RadiusSessions
            .Where(s => s.SubjectId == personId)
            .ToListAsync(TestContext.Current.CancellationToken);
        if (sessions.Count > 0)
        {
            db.RadiusSessions.RemoveRange(sessions);
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        RadiusQuotaPolicy? policy = await db.RadiusQuotaPolicies
            .FirstOrDefaultAsync(p => p.SubjectId == personId, TestContext.Current.CancellationToken);
        if (policy != null)
        {
            db.RadiusQuotaPolicies.Remove(policy);
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        ApplicationUserManager<NaturalPerson> userManager = scope.ServiceProvider.GetRequiredService<ApplicationUserManager<NaturalPerson>>();
        NaturalPerson? person = await userManager.FindByIdAsync(personId);
        if (person != null)
            await userManager.DeleteAsync(person);
    }
}
