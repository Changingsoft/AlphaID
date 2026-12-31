using Duende.IdentityServer.EntityFramework.DbContexts;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Client = Duende.IdentityServer.EntityFramework.Entities.Client;

namespace AdminWebApp.Tests;

/// <summary>
/// 密钥输入框的“复制 / 重新生成”按钮测试。
/// </summary>
[Collection(nameof(TestServerCollection))]
public class SecretInputControlsTest(AdminWebAppFactory factory)
{
    [Fact]
    public async Task CreationAndSecretPagesRenderCopyAndRegenerateButtons()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        (int clientDbId, string clientId) = await SeedClientAsync(ct);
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
        }
        finally
        {
            await RemoveClientAsync(clientDbId, clientId, ct);
        }
    }

    private async Task<(int ClientDbId, string ClientId)> SeedClientAsync(CancellationToken ct)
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
        };
        db.Clients.Add(client);
        await db.SaveChangesAsync(ct);
        return (client.Id, clientId);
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
}
