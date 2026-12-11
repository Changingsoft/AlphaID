using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using System.Net;

namespace AdminWebApp.Tests;

/// <summary>
/// 守卫测试：管理中心的每一个区域都必须要求登录。
/// </summary>
/// <remarks>
/// <para>
/// 背景：Razor Pages 的 <c>AuthorizeFolder("/")</c> 只覆盖站点根目录，<c>Areas/</c> 下的页面不受其约束。
/// 因此在补上 <c>AuthorizeAreaFolder</c> 之前，未登录用户可以直接打开（甚至 POST）区域页面。
/// </para>
/// <para>
/// 两条断言各管一头：<see cref="EveryAreaOnDiskIsRegistered"/> 防止新增区域忘记登记，
/// <see cref="AreaIndexRequiresLogin"/> 防止「登记了但策略没生效」。
/// </para>
/// </remarks>
[Collection(nameof(TestServerCollection))]
public class AreaAuthorizationGuardTest(AdminWebAppFactory factory)
{
    public static TheoryData<string> Areas => new(AdminAreas.All);

    [Fact]
    public void EveryAreaOnDiskIsRegistered()
    {
        // WebApplicationFactory 把内容根指向被测网站项目目录，因此这里读到的是真实的 Areas 目录。
        string contentRoot = factory.Services.GetRequiredService<IHostEnvironment>().ContentRootPath;
        string areasRoot = Path.Combine(contentRoot, "Areas");
        Assert.True(Directory.Exists(areasRoot), $"找不到 Areas 目录：{areasRoot}");

        string[] onDisk = Directory.GetDirectories(areasRoot)
            .Select(Path.GetFileName)
            .OfType<string>()
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        string[] registered = AdminAreas.All.OrderBy(name => name, StringComparer.Ordinal).ToArray();

        Assert.True(
            onDisk.SequenceEqual(registered),
            $"Areas/ 下的目录与 AdminAreas.All 不一致。磁盘上有：[{string.Join(", ", onDisk)}]，" +
            $"已登记：[{string.Join(", ", registered)}]。新增区域必须在 AdminAreas 里登记，" +
            "否则 Program.cs 不会给它加 AuthorizeAreaFolder，该区域将对匿名用户开放。");
    }

    [Theory]
    [MemberData(nameof(Areas))]
    public async Task AreaIndexRequiresLogin(string area)
    {
        // 不带任何身份访问区域首页，应当被质询（重定向到登录/授权），而不是拿到 200。
        HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        HttpResponseMessage response = await client.GetAsync($"/{area}", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.NotNull(response.Headers.Location);
    }

    [Theory]
    [MemberData(nameof(Areas))]
    public async Task AreaIndexServesSignedInUser(string area)
    {
        // 反过来确认「加了保护」没有把区域页挡成 404/403：登录后应直接拿到 200。
        // 关掉自动跟随重定向——否则被拒绝时会跳到 /Account/AccessDenied，那个页面也是 200，
        // 断言会假通过。
        HttpClient client = factory.CreateAuthenticatedClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        HttpResponseMessage response = await client.GetAsync($"/{area}", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
