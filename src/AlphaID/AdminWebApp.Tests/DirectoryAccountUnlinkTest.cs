using AlphaId.EntityFramework.DirectoryAccountManagement;
using AlphaIdPlatform.Identity;
using IdSubjects;
using IdSubjects.DirectoryLogon;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Text.RegularExpressions;

namespace AdminWebApp.Tests;

/// <summary>
/// 守卫测试：用户详情 - 账户 - 托管账户页支持解除关联（仅删除本系统关联关系，不影响目录服务中的账号）。
/// </summary>
[Collection(nameof(TestServerCollection))]
public class DirectoryAccountUnlinkTest(AdminWebAppFactory factory)
{
    private static readonly Regex TokenPattern =
        new("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"", RegexOptions.Compiled);

    [Fact]
    public async Task UnlinkDirectoryAccount_RemovesAssociationAndKeepsDirectoryService()
    {
        string personId = await CreatePersonAsync();
        string objectId = Guid.NewGuid().ToString();
        int serviceId = 0;
        try
        {
            serviceId = await CreateAssociationAsync(personId, objectId);

            HttpClient client = factory.CreateAuthenticatedClient(new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false
            });
            string pageUrl = $"/UserManagement/Detail/{personId}/Account/DirectoryAccounts";

            string html = await client.GetStringAsync(pageUrl, TestContext.Current.CancellationToken);
            Assert.Contains(objectId, html, StringComparison.Ordinal);
            // 页面提供解除关联操作（按钮、确认提示和中文文案）。
            string decodedPage = WebUtility.HtmlDecode(html);
            Assert.Contains("操作", decodedPage, StringComparison.Ordinal);
            Assert.Contains("移除", decodedPage, StringComparison.Ordinal);
            Assert.Contains("确定解除该托管账户的关联？", decodedPage, StringComparison.Ordinal);

            Match token = TokenPattern.Match(html);
            Assert.True(token.Success, "托管账户页未渲染防伪令牌。");

            var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = token.Groups[1].Value,
            });
            string postUrl = $"{pageUrl}?handler=Unlink&serviceId={serviceId}&objectId={Uri.EscapeDataString(objectId)}";
            HttpResponseMessage response = await client.PostAsync(postUrl, form, TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            string location = response.Headers.Location!.ToString();
            Assert.EndsWith($"/Detail/{personId}/Account/DirectoryAccounts", location, StringComparison.OrdinalIgnoreCase);

            using (IServiceScope scope = factory.Services.CreateScope())
            {
                DirectoryLogonDbContext db = scope.ServiceProvider.GetRequiredService<DirectoryLogonDbContext>();
                bool stillLinked = await db.LogonAccounts
                    .AnyAsync(a => a.ServiceId == serviceId && a.ObjectId == objectId, TestContext.Current.CancellationToken);
                Assert.False(stillLinked);

                // 解除的只是关联关系，目录服务本身不受影响（目录服务中的账号也不会被删除）。
                bool serviceExists = await db.DirectoryServices
                    .AnyAsync(s => s.Id == serviceId, TestContext.Current.CancellationToken);
                Assert.True(serviceExists);
            }

            // 页面不再显示该托管账户，并出现成功提示。
            string afterHtml = await client.GetStringAsync(pageUrl, TestContext.Current.CancellationToken);
            string decodedAfter = WebUtility.HtmlDecode(afterHtml);
            Assert.DoesNotContain(objectId, decodedAfter, StringComparison.Ordinal);
            Assert.Contains("托管账户已解除关联。", decodedAfter, StringComparison.Ordinal);
        }
        finally
        {
            await CleanupAsync(serviceId);
        }
    }

    [Fact]
    public async Task UnlinkDirectoryAccountOfAnotherUser_IsNotFoundAndKeepsAssociation()
    {
        string ownerId = await CreatePersonAsync();
        string otherId = await CreatePersonAsync();
        string objectId = Guid.NewGuid().ToString();
        int serviceId = 0;
        try
        {
            serviceId = await CreateAssociationAsync(ownerId, objectId);

            HttpClient client = factory.CreateAuthenticatedClient(new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false
            });
            string pageUrl = $"/UserManagement/Detail/{otherId}/Account/DirectoryAccounts";

            string html = await client.GetStringAsync(pageUrl, TestContext.Current.CancellationToken);
            Match token = TokenPattern.Match(html);
            Assert.True(token.Success, "托管账户页未渲染防伪令牌。");

            var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = token.Groups[1].Value,
            });
            string postUrl = $"{pageUrl}?handler=Unlink&serviceId={serviceId}&objectId={Uri.EscapeDataString(objectId)}";
            HttpResponseMessage response = await client.PostAsync(postUrl, form, TestContext.Current.CancellationToken);

            // 构造其他用户的托管账户参数不能解除不属于自己的关联。
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);

            using IServiceScope scope = factory.Services.CreateScope();
            DirectoryLogonDbContext db = scope.ServiceProvider.GetRequiredService<DirectoryLogonDbContext>();
            bool stillLinked = await db.LogonAccounts
                .AnyAsync(a => a.ServiceId == serviceId && a.ObjectId == objectId, TestContext.Current.CancellationToken);
            Assert.True(stillLinked);
        }
        finally
        {
            await CleanupAsync(serviceId);
        }
    }

    private async Task<string> CreatePersonAsync()
    {
        using IServiceScope scope = factory.Services.CreateScope();
        ApplicationUserManager<NaturalPerson> userManager = scope.ServiceProvider.GetRequiredService<ApplicationUserManager<NaturalPerson>>();
        string userName = "dir-unlink-" + Guid.NewGuid().ToString("N")[..8];
        var person = new NaturalPerson(userName);
        IdentityResult result = await userManager.CreateAsync(person);
        Assert.True(result.Succeeded);
        return person.Id;
    }

    private async Task<int> CreateAssociationAsync(string personId, string objectId)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        DirectoryLogonDbContext db = scope.ServiceProvider.GetRequiredService<DirectoryLogonDbContext>();
        var service = new DirectoryService
        {
            Name = "test-dir-" + Guid.NewGuid().ToString("N")[..8],
            Type = LdapType.ADLDS,
            ServerAddress = "localhost:389",
            RootDn = "DC=test,DC=local",
            DefaultUserAccountContainer = "CN=Users,DC=test,DC=local",
            UpnSuffix = "test.local",
        };
        db.DirectoryServices.Add(service);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        db.LogonAccounts.Add(new DirectoryAccount(service, personId, objectId));
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return service.Id;
    }

    private async Task CleanupAsync(int serviceId)
    {
        if (serviceId == 0)
            return;

        using IServiceScope scope = factory.Services.CreateScope();
        DirectoryLogonDbContext db = scope.ServiceProvider.GetRequiredService<DirectoryLogonDbContext>();
        List<DirectoryAccount> accounts = await db.LogonAccounts
            .Where(a => a.ServiceId == serviceId)
            .ToListAsync(TestContext.Current.CancellationToken);
        if (accounts.Count > 0)
        {
            db.LogonAccounts.RemoveRange(accounts);
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        DirectoryService? service = await db.DirectoryServices
            .FirstOrDefaultAsync(s => s.Id == serviceId, TestContext.Current.CancellationToken);
        if (service != null)
        {
            db.DirectoryServices.Remove(service);
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }
    }
}
