using AdminWebApp;
using Microsoft.AspNetCore.Mvc.Testing;
using System.Net;

namespace AdminWebApp.Tests;

/// <summary>
/// 守卫测试：RADIUS 新增表单字段的标签与枚举选项必须随语言本地化，不能直接显示英文枚举成员名。
/// </summary>
[Collection(nameof(TestServerCollection))]
public class RadiusFormLocalizationTest(AdminWebAppFactory factory)
{
    [Fact]
    public async Task QuotaEditForm_ShowsLocalizedLabelsAndActionOptions()
    {
        HttpClient client = factory.CreateAuthenticatedClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
        });

        string html = await client.GetStringAsync("/Radius/Quotas/Edit", TestContext.Current.CancellationToken);
        string decoded = WebUtility.HtmlDecode(html);

        Assert.Contains("超限动作", decoded, StringComparison.Ordinal);
        Assert.Contains("并发终端上限", decoded, StringComparison.Ordinal);
        Assert.Contains("上行配额（字节）", decoded, StringComparison.Ordinal);
        Assert.Contains(">拒绝接入<", decoded, StringComparison.Ordinal);
        Assert.Contains(">限速<", decoded, StringComparison.Ordinal);
        Assert.Contains(">仅留认证页<", decoded, StringComparison.Ordinal);
        Assert.DoesNotContain(">PortalOnly<", decoded, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ClientNewForm_ShowsLocalizedCapabilityLabelsAndOptions()
    {
        HttpClient client = factory.CreateAuthenticatedClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
        });

        string html = await client.GetStringAsync("/Radius/Clients/New", TestContext.Current.CancellationToken);
        string decoded = WebUtility.HtmlDecode(html);

        Assert.Contains("限速能力", decoded, StringComparison.Ordinal);
        Assert.Contains("仅留认证页能力", decoded, StringComparison.Ordinal);
        Assert.Contains("支持 CoA", decoded, StringComparison.Ordinal);
        Assert.Contains("CoA 端口", decoded, StringComparison.Ordinal);
        Assert.Contains("CoA 共享密钥", decoded, StringComparison.Ordinal);
        Assert.Contains(">动态 VLAN<", decoded, StringComparison.Ordinal);
        Assert.Contains(">Cisco URL 重定向<", decoded, StringComparison.Ordinal);
        Assert.DoesNotContain(">DynamicVlan<", decoded, StringComparison.Ordinal);
        Assert.DoesNotContain(">CiscoUrlRedirect<", decoded, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DeviceNewForm_ShowsLocalizedSubjectLabel()
    {
        HttpClient client = factory.CreateAuthenticatedClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
        });

        string html = await client.GetStringAsync("/Radius/Devices/New", TestContext.Current.CancellationToken);
        string decoded = WebUtility.HtmlDecode(html);

        Assert.Contains("主体", decoded, StringComparison.Ordinal);
    }
}
