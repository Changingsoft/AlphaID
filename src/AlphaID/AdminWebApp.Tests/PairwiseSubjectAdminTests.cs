using AlphaId.EntityFramework;
using AlphaIdPlatform.Oidc;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Text.RegularExpressions;
using Client = Duende.IdentityServer.EntityFramework.Entities.Client;

namespace AdminWebApp.Tests;

/// <summary>
/// 结对主体标识（Pairwise Subject）在管理后台的页面与重置流程测试。
/// </summary>
[Collection(nameof(TestServerCollection))]
public class PairwiseSubjectAdminTests(AdminWebAppFactory factory)
{
    private const string LiubeiId = "d2480421-8a15-4292-8e8f-06985a1f645b";
    private const string Salt = "admin-pairwise-salt-0123";

    private static readonly Regex TokenPattern =
        new("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"", RegexOptions.Compiled);

    [Fact]
    public async Task NewClientPagesRenderPairwiseCheckboxCheckedByDefault()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        HttpClient client = factory.CreateAuthenticatedClient();

        foreach (string url in new[]
                 {
                     "/OpenIDConnect/Clients/New/Confidential",
                     "/OpenIDConnect/Clients/New/Public",
                     "/OpenIDConnect/Clients/New/Custom",
                 })
        {
            string html = await client.GetStringAsync(url, ct);
            Match match = Regex.Match(html, "<input[^>]*name=\"(?:Input\\.)?EnablePairwiseSubject\"[^>]*>");
            Assert.True(match.Success, $"{url} 未渲染启用结对主体标识复选框。");
            Assert.Contains("checked", match.Value, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task CustomCreationGeneratesSaltOnlyWhenPairwiseEnabled()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string clientIdEnabled = "new-pw-on-" + Guid.NewGuid().ToString("N");
        string clientIdDisabled = "new-pw-off-" + Guid.NewGuid().ToString("N");
        int? enabledDbId = null;
        int? disabledDbId = null;
        try
        {
            HttpClient client = factory.CreateAuthenticatedClient(new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
            });
            Match token = TokenPattern.Match(await client.GetStringAsync("/OpenIDConnect/Clients/New/Custom", ct));
            Assert.True(token.Success, "创建客户端页未渲染防伪令牌。");

            using HttpResponseMessage enabledResponse = await client.PostAsync(
                "/OpenIDConnect/Clients/New/Custom",
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["__RequestVerificationToken"] = token.Groups[1].Value,
                    ["ClientId"] = clientIdEnabled,
                    ["Input.ClientName"] = "Pairwise On Client",
                    ["Input.ClientSecret"] = "new-client-secret",
                    ["Input.DefaultGrantType"] = "authorization_code",
                    ["Input.EnablePairwiseSubject"] = "true",
                }),
                ct);
            Assert.Equal(HttpStatusCode.Redirect, enabledResponse.StatusCode);
            enabledDbId = await FindClientDbIdAsync(clientIdEnabled, ct);

            using (IServiceScope scope = factory.Services.CreateScope())
            {
                ConfigurationDbContext db = scope.ServiceProvider.GetRequiredService<ConfigurationDbContext>();
                Client created = await db.Clients.SingleAsync(c => c.ClientId == clientIdEnabled, ct);
                Assert.False(string.IsNullOrWhiteSpace(created.PairWiseSubjectSalt));
                Assert.Equal(43, created.PairWiseSubjectSalt!.Length);
                Assert.Matches("^[A-Za-z0-9_-]{43}$", created.PairWiseSubjectSalt);
            }

            using HttpResponseMessage disabledResponse = await client.PostAsync(
                "/OpenIDConnect/Clients/New/Custom",
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["__RequestVerificationToken"] = token.Groups[1].Value,
                    ["ClientId"] = clientIdDisabled,
                    ["Input.ClientName"] = "Pairwise Off Client",
                    ["Input.ClientSecret"] = "new-client-secret",
                    ["Input.DefaultGrantType"] = "authorization_code",
                    ["Input.EnablePairwiseSubject"] = "false",
                }),
                ct);
            Assert.Equal(HttpStatusCode.Redirect, disabledResponse.StatusCode);
            disabledDbId = await FindClientDbIdAsync(clientIdDisabled, ct);

            using (IServiceScope scope = factory.Services.CreateScope())
            {
                ConfigurationDbContext db = scope.ServiceProvider.GetRequiredService<ConfigurationDbContext>();
                Client created = await db.Clients.SingleAsync(c => c.ClientId == clientIdDisabled, ct);
                Assert.True(string.IsNullOrEmpty(created.PairWiseSubjectSalt));
            }
        }
        finally
        {
            if (enabledDbId.HasValue)
                await CleanupAsync(enabledDbId.Value, clientIdEnabled, ct);
            if (disabledDbId.HasValue)
                await CleanupAsync(disabledDbId.Value, clientIdDisabled, ct);
        }
    }

    private async Task<int> FindClientDbIdAsync(string clientId, CancellationToken ct)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        ConfigurationDbContext db = scope.ServiceProvider.GetRequiredService<ConfigurationDbContext>();
        return await db.Clients.Where(c => c.ClientId == clientId).Select(c => c.Id).SingleAsync(ct);
    }

    [Fact]
    public async Task UserDetailShowsPairwiseClients()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clientDbId = await SeedClientAsync(ct);
        string clientId = await GetClientIdAsync(clientDbId, ct);
        try
        {
            string pairwise = await CreateMappingAsync(clientId, ct);

            HttpClient client = factory.CreateAuthenticatedClient();
            string html = await client.GetStringAsync($"/UserManagement/Detail/{LiubeiId}/OidcClients", ct);

            Assert.Contains(clientId, html, StringComparison.Ordinal);
            Assert.Contains($"<code>{pairwise}</code>", html, StringComparison.Ordinal);
        }
        finally
        {
            await CleanupAsync(clientDbId, clientId, ct);
        }
    }

    [Fact]
    public async Task ClientAdvancedPageResetsPairwiseMappingsWithConfirmation()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int clientDbId = await SeedClientAsync(ct);
        string clientId = await GetClientIdAsync(clientDbId, ct);
        try
        {
            await CreateMappingAsync(clientId, ct);

            HttpClient client = factory.CreateAuthenticatedClient(new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
            });
            string pageUrl = $"/OpenIDConnect/Clients/Detail/{clientDbId}/Advanced";
            string html = await client.GetStringAsync(pageUrl, ct);
            Assert.Contains("Input.PairWiseSubjectSalt", html, StringComparison.Ordinal);
            Assert.Contains("ResetPairwise", html, StringComparison.Ordinal);
            Match token = TokenPattern.Match(html);
            Assert.True(token.Success, "页面未渲染防伪令牌。");

            // 确认的 ClientId 不匹配时不重置。
            using HttpResponseMessage mismatch = await client.PostAsync(
                $"{pageUrl}?handler=ResetPairwise",
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["__RequestVerificationToken"] = token.Groups[1].Value,
                    ["confirmClientId"] = "wrong-client-id",
                }),
                ct);
            Assert.Equal(HttpStatusCode.Redirect, mismatch.StatusCode);
            using (IServiceScope scope = factory.Services.CreateScope())
            {
                AlphaIdDbContext db = scope.ServiceProvider.GetRequiredService<AlphaIdDbContext>();
                Assert.True(await db.PairwiseSubjects.AnyAsync(p => p.ClientId == clientId && p.ResetAt == null, ct));
            }

            // 正确输入后重置：旧行软失效，活跃行清零。
            using HttpResponseMessage reset = await client.PostAsync(
                $"{pageUrl}?handler=ResetPairwise",
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["__RequestVerificationToken"] = token.Groups[1].Value,
                    ["confirmClientId"] = clientId,
                }),
                ct);
            Assert.Equal(HttpStatusCode.Redirect, reset.StatusCode);

            using (IServiceScope scope = factory.Services.CreateScope())
            {
                AlphaIdDbContext db = scope.ServiceProvider.GetRequiredService<AlphaIdDbContext>();
                Assert.False(await db.PairwiseSubjects.AnyAsync(p => p.ClientId == clientId && p.ResetAt == null, ct));
                Assert.True(await db.PairwiseSubjects.AnyAsync(p => p.ClientId == clientId && p.ResetAt != null, ct));
            }
        }
        finally
        {
            await CleanupAsync(clientDbId, clientId, ct);
        }
    }

    private async Task<int> SeedClientAsync(CancellationToken ct)
    {
        string clientId = "admin-pw-" + Guid.NewGuid().ToString("N");
        using IServiceScope scope = factory.Services.CreateScope();
        ConfigurationDbContext db = scope.ServiceProvider.GetRequiredService<ConfigurationDbContext>();
        Client client = new()
        {
            ClientId = clientId,
            ClientName = "Admin Pairwise Test Client",
            Enabled = true,
            Created = DateTime.UtcNow,
            PairWiseSubjectSalt = Salt,
        };
        db.Clients.Add(client);
        await db.SaveChangesAsync(ct);
        return client.Id;
    }

    private async Task<string> GetClientIdAsync(int clientDbId, CancellationToken ct)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        ConfigurationDbContext db = scope.ServiceProvider.GetRequiredService<ConfigurationDbContext>();
        return await db.Clients.Where(c => c.Id == clientDbId).Select(c => c.ClientId).SingleAsync(ct);
    }

    private async Task<string> CreateMappingAsync(string clientId, CancellationToken ct)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        IPairwiseSubjectService pairwise = scope.ServiceProvider.GetRequiredService<IPairwiseSubjectService>();
        return await pairwise.GetSubjectIdAsync(clientId, Salt, LiubeiId, ct);
    }

    private async Task CleanupAsync(int clientDbId, string clientId, CancellationToken ct)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        AlphaIdDbContext alphaDb = scope.ServiceProvider.GetRequiredService<AlphaIdDbContext>();
        await alphaDb.PairwiseSubjects.Where(p => p.ClientId == clientId).ExecuteDeleteAsync(ct);

        ConfigurationDbContext configDb = scope.ServiceProvider.GetRequiredService<ConfigurationDbContext>();
        Client? client = await configDb.Clients.FirstOrDefaultAsync(c => c.Id == clientDbId, ct);
        if (client != null)
        {
            configDb.Clients.Remove(client);
            await configDb.SaveChangesAsync(ct);
        }
    }
}
