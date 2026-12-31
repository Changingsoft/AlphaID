using Duende.IdentityServer.EntityFramework.DbContexts;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Client = Duende.IdentityServer.EntityFramework.Entities.Client;

namespace AdminWebApp.Tests;

/// <summary>
/// 密钥输入框的“复制 / 重新生成”按钮，以及编辑密钥页的密钥轮换测试。
/// </summary>
[Collection(nameof(TestServerCollection))]
public class SecretInputControlsTest(AdminWebAppFactory factory)
{
    private static readonly Regex TokenPattern =
        new("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"", RegexOptions.Compiled);

    [Fact]
    public async Task CreationAndSecretPagesRenderCopyAndRegenerateButtons()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (int clientDbId, int secretId, string clientId) = await SeedClientAsync("seed-secret", ct);
        try
        {
            HttpClient client = factory.CreateAuthenticatedClient();

            string confidential = await client.GetStringAsync("/OpenIDConnect/Clients/New/Confidential", ct);
            Assert.Contains("data-copy-target=\"#ClientId\"", confidential, StringComparison.Ordinal);
            Assert.Contains("data-regenerate-secret=\"#ClientSecret\"", confidential, StringComparison.Ordinal);
            Assert.Contains("data-copy-target=\"#ClientSecret\"", confidential, StringComparison.Ordinal);
            Assert.Contains("secret-input.js", confidential, StringComparison.Ordinal);

            string publicClient = await client.GetStringAsync("/OpenIDConnect/Clients/New/Public", ct);
            Assert.Contains("data-copy-target=\"#ClientId\"", publicClient, StringComparison.Ordinal);
            Assert.Contains("secret-input.js", publicClient, StringComparison.Ordinal);

            string custom = await client.GetStringAsync("/OpenIDConnect/Clients/New/Custom", ct);
            Assert.Contains("data-regenerate-secret=\"#Input_ClientSecret\"", custom, StringComparison.Ordinal);
            Assert.Contains("data-copy-target=\"#Input_ClientSecret\"", custom, StringComparison.Ordinal);

            LinkGenerator links = factory.Services.GetRequiredService<LinkGenerator>();
            string detailUrl = links.GetPathByPage("/Clients/Detail/Index",
                values: new { area = "OpenIDConnect", anchor = clientDbId })!;
            string detailHtml = await client.GetStringAsync(detailUrl, ct);
            Assert.Contains("data-copy-target=\"#Input_ClientId\"", detailHtml, StringComparison.Ordinal);
            Assert.Contains("secret-input.js", detailHtml, StringComparison.Ordinal);

            string createUrl = links.GetPathByPage("/Clients/Detail/CreateSecret",
                values: new { area = "OpenIDConnect", anchor = clientDbId })!;
            string createSecret = await client.GetStringAsync(createUrl, ct);
            Assert.Contains("data-regenerate-secret=\"#Input_Secret\"", createSecret, StringComparison.Ordinal);
            Assert.Contains("data-copy-target=\"#Input_Secret\"", createSecret, StringComparison.Ordinal);

            string editUrl = links.GetPathByPage("/Clients/Detail/EditSecret",
                values: new { area = "OpenIDConnect", anchor = clientDbId, secretId })!;
            string editSecret = await client.GetStringAsync(editUrl, ct);
            Assert.Contains("data-regenerate-secret=\"#Input_NewSecret\"", editSecret, StringComparison.Ordinal);
            Assert.Contains("data-copy-target=\"#Input_NewSecret\"", editSecret, StringComparison.Ordinal);
        }
        finally
        {
            await RemoveClientAsync(clientDbId, clientId, ct);
        }
    }

    [Fact]
    public async Task EditSecretCanRotateSecretWhenNewValueProvided()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (int clientDbId, int secretId, string clientId) = await SeedClientAsync("old-secret", ct);
        try
        {
            LinkGenerator links = factory.Services.GetRequiredService<LinkGenerator>();
            string editUrl = links.GetPathByPage("/Clients/Detail/EditSecret",
                values: new { area = "OpenIDConnect", anchor = clientDbId, secretId })!;

            HttpClient client = factory.CreateAuthenticatedClient(new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
            });
            Match token = TokenPattern.Match(await client.GetStringAsync(editUrl, ct));
            Assert.True(token.Success, "编辑密钥页未渲染防伪令牌。");

            // 留空新密钥：现有密钥保持不变。
            using HttpResponseMessage keepResponse = await client.PostAsync(editUrl,
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["__RequestVerificationToken"] = token.Groups[1].Value,
                    ["Input.Description"] = "keep",
                }), ct);
            Assert.Equal(HttpStatusCode.Redirect, keepResponse.StatusCode);
            using (IServiceScope scope = factory.Services.CreateScope())
            {
                ConfigurationDbContext db = scope.ServiceProvider.GetRequiredService<ConfigurationDbContext>();
                Client stored = await db.Clients.Include(c => c.ClientSecrets).SingleAsync(c => c.Id == clientDbId, ct);
                Assert.Equal(Hash("old-secret"), stored.ClientSecrets.Single(s => s.Id == secretId).Value);
            }

            // 提供新密钥：哈希被替换。
            using HttpResponseMessage rotateResponse = await client.PostAsync(editUrl,
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["__RequestVerificationToken"] = token.Groups[1].Value,
                    ["Input.NewSecret"] = "new-secret",
                    ["Input.Description"] = "rotated",
                }), ct);
            Assert.Equal(HttpStatusCode.Redirect, rotateResponse.StatusCode);
            using (IServiceScope scope = factory.Services.CreateScope())
            {
                ConfigurationDbContext db = scope.ServiceProvider.GetRequiredService<ConfigurationDbContext>();
                Client stored = await db.Clients.Include(c => c.ClientSecrets).SingleAsync(c => c.Id == clientDbId, ct);
                Assert.Equal(Hash("new-secret"), stored.ClientSecrets.Single(s => s.Id == secretId).Value);
            }
        }
        finally
        {
            await RemoveClientAsync(clientDbId, clientId, ct);
        }
    }

    private async Task<(int ClientDbId, int SecretId, string ClientId)> SeedClientAsync(string secret, CancellationToken ct)
    {
        string clientId = "secret-tools-" + Guid.NewGuid().ToString("N");
        using IServiceScope scope = factory.Services.CreateScope();
        ConfigurationDbContext db = scope.ServiceProvider.GetRequiredService<ConfigurationDbContext>();
        Client client = new()
        {
            ClientId = clientId,
            ClientName = "Secret Tools Test Client",
            Enabled = true,
            Created = DateTime.UtcNow,
            ClientSecrets =
            [
                new Duende.IdentityServer.EntityFramework.Entities.ClientSecret
                {
                    Type = "SharedSecret",
                    Value = Hash(secret),
                    Created = DateTime.UtcNow,
                },
            ],
        };
        db.Clients.Add(client);
        await db.SaveChangesAsync(ct);
        return (client.Id, client.ClientSecrets.Single().Id, clientId);
    }

    private async Task RemoveClientAsync(int clientDbId, string clientId, CancellationToken ct)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        ConfigurationDbContext db = scope.ServiceProvider.GetRequiredService<ConfigurationDbContext>();
        Client? client = await db.Clients.Include(c => c.ClientSecrets).FirstOrDefaultAsync(c => c.Id == clientDbId, ct);
        if (client != null)
        {
            db.Clients.Remove(client);
            await db.SaveChangesAsync(ct);
        }
    }

    private static string Hash(string secret)
    {
        return Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));
    }
}
