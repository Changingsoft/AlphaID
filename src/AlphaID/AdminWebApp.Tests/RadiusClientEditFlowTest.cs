using AlphaId.EntityFramework;
using AlphaId.Radius;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Text.RegularExpressions;

namespace AdminWebApp.Tests;

/// <summary>
/// 守卫测试：RADIUS 客户端编辑页保存后，必须跳回客户端列表并给出保存成功提示。
/// </summary>
/// <remarks>
/// 曾经的实现是 <c>RedirectToPage("Index")</c>，它相对当前页目录解析成
/// <c>/Radius/Clients/Detail/Index</c>，带着 anchor 跳回自己 —— 用户看到的是"点了保存毫无反应"。
/// </remarks>
[Collection(nameof(TestServerCollection))]
public class RadiusClientEditFlowTest(AdminWebAppFactory factory)
{
    private static readonly Regex TokenPattern =
        new("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"", RegexOptions.Compiled);

    [Fact]
    public async Task SavingClientReturnsToListAndShowsSuccessMessage()
    {
        int id = await SeedClientAsync();
        try
        {
            HttpClient client = factory.CreateAuthenticatedClient(new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false
            });

            // 先取表单页拿防伪令牌（同时让测试客户端拿到防伪 Cookie）。
            string editHtml = await client.GetStringAsync($"/Radius/Clients/Detail/{id}", TestContext.Current.CancellationToken);
            Match token = TokenPattern.Match(editHtml);
            Assert.True(token.Success, "编辑页未渲染防伪令牌。");

            var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = token.Groups[1].Value,
                ["Input.Name"] = "edited-client",
                ["Input.IpAddress"] = "10.77.0.0/24",
                ["Input.Enabled"] = "true",
                ["Input.AllowPap"] = "true",
                ["Input.AllowPeap"] = "true",
            });

            HttpResponseMessage response = await client.PostAsync(
                $"/Radius/Clients/Detail/{id}", form, TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.Equal("/Radius/Clients", response.Headers.Location!.ToString());

            // 跟随重定向后应当看到成功提示。
            string listHtml = await client.GetStringAsync("/Radius/Clients", TestContext.Current.CancellationToken);
            Assert.Contains("alert alert-success", listHtml, StringComparison.Ordinal);
        }
        finally
        {
            await RemoveClientAsync(id);
        }
    }

    private async Task<int> SeedClientAsync()
    {
        using IServiceScope scope = factory.Services.CreateScope();
        RadiusDbContext db = scope.ServiceProvider.GetRequiredService<RadiusDbContext>();
        var client = new RadiusClient("edit-flow-test", "10.76.0.0/24", "shared-secret");
        db.RadiusClients.Add(client);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return client.Id;
    }

    private async Task RemoveClientAsync(int id)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        RadiusDbContext db = scope.ServiceProvider.GetRequiredService<RadiusDbContext>();
        RadiusClient? client = await db.RadiusClients.FirstOrDefaultAsync(c => c.Id == id, TestContext.Current.CancellationToken);
        if (client != null)
        {
            db.RadiusClients.Remove(client);
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }
    }
}
