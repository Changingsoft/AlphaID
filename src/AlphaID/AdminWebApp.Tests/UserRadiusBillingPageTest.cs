using AlphaId.EntityFramework;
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
