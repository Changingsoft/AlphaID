namespace AdminWebApp.Areas.Radius.Pages.Settings;

public class IndexModel(IConfiguration configuration) : PageModel
{
    /// <summary>
    /// RADIUS 服务器协议参数（只读展示）。值来源于 <c>RadiusServer</c> 配置节，
    /// 与 <c>AlphaId.RadiusService.RadiusServerOptions</c> 的默认值保持一致。
    /// 本页面仅展示，修改需编辑 RadiusService 的配置文件（appsettings.json）。
    /// </summary>
    /// <remarks>
    /// 名称与说明只暴露本地化键，由视图用 <c>IViewLocalizer</c> 取词条，
    /// 这样所有文案都留在页面对应的资源文件里，与其它页面一致。
    /// </remarks>
    public IReadOnlyList<ParameterItem> Parameters { get; set; } = [];

    public void OnGet()
    {
        IConfigurationSection section = configuration.GetSection("RadiusServer");

        Parameters =
        [
            new ParameterItem("Listen address", Get(section, "ListenAddress", "0.0.0.0"), "RADIUS authentication listen address."),
            new ParameterItem("Authentication port", Get(section, "AuthenticationPort", "1812"), "Standard RADIUS authentication port (RFC 2865)."),
            new ParameterItem("Accounting port", Get(section, "AccountingPort", "1813"), "Standard RADIUS accounting port (RFC 2866)."),
            new ParameterItem("Receive buffer size", Get(section, "ReceiveBufferSize", "4096"), "Receive buffer size in bytes."),
            new ParameterItem("Response cache TTL", Get(section, "ResponseCacheTtlSeconds", "10"), "Authentication response cache TTL in seconds, used to de-duplicate retransmitted requests."),
            new ParameterItem("Accounting interim interval", Get(section, "AccountingInterimIntervalSeconds", "0"), "Accounting interim update interval in seconds; 0 means Acct-Interim-Interval is not sent."),
            new ParameterItem("State signing key", Mask(Get(section, "StateSigningKey", "")), "HMAC signing key for EAP session State tokens (sensitive, shown masked)."),
        ];
    }

    private static string Get(IConfigurationSection section, string key, string defaultValue)
    {
        string? value = section[key];
        return string.IsNullOrWhiteSpace(value) ? defaultValue : value;
    }

    /// <summary>
    /// 脱敏显示密钥；未配置时返回空字符串，由视图换成对应的提示文案。
    /// </summary>
    private static string Mask(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "";
        return value.Length <= 4 ? "****" : $"{value[..2]}****";
    }

    /// <summary>
    /// 一行参数。<see cref="Name"/> 与 <see cref="Description"/> 是本地化键而非最终文案。
    /// </summary>
    public class ParameterItem(string name, string value, string description)
    {
        public string Name { get; } = name;

        public string Value { get; } = value;

        public string Description { get; } = description;
    }
}
