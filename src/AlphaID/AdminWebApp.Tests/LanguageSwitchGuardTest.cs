using AspNetWebLib;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace AdminWebApp.Tests;

/// <summary>
/// 守卫测试：抬头上的语言/区域切换必须真的生效。
/// </summary>
/// <remarks>
/// <para>
/// 切换语言写入的是 <see cref="CookieRequestCultureProvider"/> 的 Cookie，而登录用户还带着账户里的
/// <c>locale</c> 声明（由 <see cref="UserCultureProvider"/> 读取）。两者的先后顺序决定谁说了算：
/// Cookie 必须排在用户声明之前，否则账户 locale 永远盖过用户的手动选择，表现为「切换没反应」。
/// </para>
/// <para>
/// 历史上 <c>Program.cs</c> 用的是 <c>Insert(1, ...)</c>，而默认列表是
/// <c>[QueryString, Cookie, AcceptLanguageHeader]</c>——插到 1 正好把 Cookie 挤到后面，于是切换失效。
/// </para>
/// </remarks>
[Collection(nameof(TestServerCollection))]
public class LanguageSwitchGuardTest(AdminWebAppFactory factory)
{
    [Fact]
    public void CookieProviderPrecedesUserLocaleProvider()
    {
        IList<IRequestCultureProvider> providers = factory.Services
            .GetRequiredService<IOptions<RequestLocalizationOptions>>().Value.RequestCultureProviders;

        int cookieIndex = IndexOf<CookieRequestCultureProvider>(providers);
        int userIndex = IndexOf<UserCultureProvider>(providers);

        Assert.True(cookieIndex >= 0, "未注册 CookieRequestCultureProvider，语言切换无从生效。");
        Assert.True(userIndex >= 0, "未注册 UserCultureProvider。");
        Assert.True(
            cookieIndex < userIndex,
            $"Cookie 提供器（索引 {cookieIndex}）必须排在 UserCultureProvider（索引 {userIndex}）之前，" +
            $"否则账户 locale 声明会盖过用户手动选择的语言。当前顺序：{string.Join(" -> ", providers.Select(p => p.GetType().Name))}");
    }

    [Fact]
    public async Task ManualSelectionOverridesAccountLocale()
    {
        // 测试主体带着 locale=zh-CN 声明；显式选择 en-US 后界面必须变成英文。
        HttpClient client = factory.CreateAuthenticatedClient();
        client.DefaultRequestHeaders.Add("Cookie",
            $"{CookieRequestCultureProvider.DefaultCookieName}=" +
            CookieRequestCultureProvider.MakeCookieValue(new RequestCulture("en-US")));

        string html = await client.GetStringAsync("/Radius/Clients", TestContext.Current.CancellationToken);

        Assert.Contains("Authentication methods", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WithoutSelectionAccountLocaleApplies()
    {
        // 没有任何手动选择时，仍应由账户 locale（zh-CN）决定，英文表头不应出现。
        HttpClient client = factory.CreateAuthenticatedClient();

        string html = await client.GetStringAsync("/Radius/Clients", TestContext.Current.CancellationToken);

        Assert.DoesNotContain("Authentication methods", html, StringComparison.Ordinal);
    }

    private static int IndexOf<T>(IList<IRequestCultureProvider> providers)
    {
        for (int i = 0; i < providers.Count; i++)
        {
            if (providers[i] is T)
                return i;
        }

        return -1;
    }
}
