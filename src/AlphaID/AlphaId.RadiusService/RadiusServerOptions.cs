using AlphaId.Radius.Accounting;

namespace AlphaId.RadiusService;

/// <summary>
/// RADIUS 服务配置选项。
/// </summary>
public class RadiusServerOptions
{
    /// <summary>
    /// 配置节名称。
    /// </summary>
    public const string SectionName = "RadiusServer";

    /// <summary>
    /// 认证监听地址（默认 0.0.0.0）。
    /// </summary>
    public string ListenAddress { get; set; } = "0.0.0.0";

    /// <summary>
    /// 认证监听端口（RADIUS 标准认证端口为 1812）。
    /// </summary>
    public int AuthenticationPort { get; set; } = 1812;

    /// <summary>
    /// 计费监听端口（RADIUS 标准计费端口为 1813）。当前版本暂不启用计费，保留配置以便后续扩展。
    /// </summary>
    public int AccountingPort { get; set; } = 1813;

    /// <summary>
    /// 接收缓冲区大小（字节）。
    /// </summary>
    public int ReceiveBufferSize { get; set; } = 4096;

    /// <summary>
    /// 认证响应缓存 TTL（秒）。用于请求重传去重（RFC 2865 §2.5）：
    /// 缓存单轮认证的最终响应，重传请求命中时直接重发，避免重复执行认证副作用。
    /// 默认 10 秒，覆盖 NAS 典型的秒级重传窗口。
    /// </summary>
    public int ResponseCacheTtlSeconds { get; set; } = 10;

    /// <summary>
    /// 计费更新间隔（秒）。认证成功（Access-Accept）时下发给 NAS 的
    /// Acct-Interim-Interval 属性（RFC 2869 §5.28），指示 NAS 每隔该周期上报一次
    /// Interim-Update 计费报文。默认 60 秒：在线状态与流量阈值依赖周期上报，
    /// 设为 0 表示不下发该属性（由 NAS 自行决定，流量类阈值只能等 Stop 才结算）。
    /// </summary>
    public int AccountingInterimIntervalSeconds { get; set; } = 60;

    /// <summary>
    /// 配置了配额策略的用户在 Access-Accept 中下发的 Session-Timeout（秒），作为不支持 CoA 的 NAS 的兜底：
    /// 到点强制重新认证，使拒绝 / 限速 / 仅留认证页等策略最迟在一个周期内生效。默认 120 秒；0 表示不下发。
    /// </summary>
    public int ReauthIntervalSeconds { get; set; } = 120;

    /// <summary>
    /// 计费周期（自然月）所用的时区标识（IANA，如 <c>Asia/Shanghai</c>）。
    /// 会话开始时间换算到该时区后取 <c>yyyyMM</c> 作为周期键。未配置或无法解析时回退到 Asia/Shanghai。
    /// </summary>
    public string BillingTimeZoneId { get; set; } = BillingPeriod.DefaultTimeZoneId;

    /// <summary>
    /// EAP 会话 State 令牌的 HMAC-SHA256 签名密钥（防伪造）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 用于对下发给客户端的 State 令牌签名，防止攻击者伪造 State 导致会话串扰/劫持。
    /// 建议配置为足够随机的字符串（至少 32 字节）。多实例部署时各实例必须共享同一密钥，
    /// 否则一个实例下发的 State 在另一个实例上无法校验。
    /// </para>
    /// <para>
    /// 若未配置，服务端将在进程启动时生成一次性随机密钥——此时进程重启后旧 State 失效
    /// （内存会话本就会随重启丢失，通常可接受），但不适用于多实例负载均衡场景。
    /// </para>
    /// </remarks>
    public string? StateSigningKey { get; set; }
}
