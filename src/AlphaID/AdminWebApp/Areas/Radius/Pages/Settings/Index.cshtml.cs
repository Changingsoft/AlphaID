using Microsoft.AspNetCore.Mvc.RazorPages;

namespace AdminWebApp.Areas.Radius.Pages.Settings;

public class IndexModel(IConfiguration configuration) : PageModel
{
    /// <summary>
    /// RADIUS 服务器协议参数（只读展示）。值来源于 <c>RadiusServer</c> 配置节，
    /// 与 <c>AlphaId.RadiusService.RadiusServerOptions</c> 的默认值保持一致。
    /// 本页面仅展示，修改需编辑 RadiusService 的配置文件（appsettings.json）。
    /// </summary>
    public IReadOnlyList<ParameterItem> Parameters { get; set; } = [];

    public void OnGet()
    {
        IConfigurationSection section = configuration.GetSection("RadiusServer");

        Parameters =
        [
            new ParameterItem("Listen address", Get(section, "ListenAddress", "0.0.0.0"), "RADIUS 认证监听地址。"),
            new ParameterItem("Authentication port", Get(section, "AuthenticationPort", "1812"), "RADIUS 标准认证端口（RFC 2865）。"),
            new ParameterItem("Accounting port", Get(section, "AccountingPort", "1813"), "RADIUS 标准计费端口（RFC 2866）。"),
            new ParameterItem("Receive buffer size", Get(section, "ReceiveBufferSize", "4096"), "接收缓冲区大小（字节）。"),
            new ParameterItem("Response cache TTL", Get(section, "ResponseCacheTtlSeconds", "10"), "认证响应缓存 TTL（秒），用于请求重传去重。"),
            new ParameterItem("Accounting interim interval", Get(section, "AccountingInterimIntervalSeconds", "0"), "计费更新间隔（秒），0 表示不下发 Acct-Interim-Interval。"),
            new ParameterItem("State signing key", Mask(Get(section, "StateSigningKey", "")), "EAP 会话 State 令牌的 HMAC 签名密钥（敏感，脱敏显示）。"),
        ];
    }

    private static string Get(IConfigurationSection section, string key, string defaultValue)
    {
        string? value = section[key];
        return string.IsNullOrWhiteSpace(value) ? defaultValue : value;
    }

    private static string Mask(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "(not configured — a random key is generated at startup)";
        return value.Length <= 4 ? "****" : $"{value[..2]}****";
    }

    public class ParameterItem(string name, string value, string description)
    {
        public string Name { get; } = name;

        public string Value { get; } = value;

        public string Description { get; } = description;
    }
}
