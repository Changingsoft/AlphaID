using AlphaId.Radius.Authentication;
using AlphaId.RadiusService;
using AlphaId.RadiusService.Authentication;
using AlphaId.RadiusService.Eap;
using AlphaId.RadiusService.Security;
using Serilog;

var builder = Host.CreateApplicationBuilder(args);

// 日志。
builder.Services.AddSerilog((services, configuration) =>
{
    configuration
        .ReadFrom.Configuration(builder.Configuration)
        .ReadFrom.Services(services)
        .Enrich.FromLogContext()
        .WriteTo.Console();
});

// 配置。
builder.Services.Configure<RadiusServerOptions>(builder.Configuration.GetSection(RadiusServerOptions.SectionName));
builder.Services.Configure<PeapCertificateOptions>(builder.Configuration.GetSection(PeapCertificateOptions.SectionName));

// 共享数据库：连接字符串。
string connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("未配置连接字符串 ConnectionStrings:DefaultConnection。");

// 注册 Alpha ID 平台服务（含 ApplicationUserManager<NaturalPerson>、DbContext 等）。
var platform = builder.Services.AddAlphaIdPlatform();
platform.AddEntityFramework(options => options.UseAlphaIdSqlServer(connectionString));

// RADIUS 服务基于 Generic Host（Worker 模板），不像 Web Host 那样自动注册
// ASP.NET Core Data Protection。而 AddAlphaIdPlatform 里的 AddDefaultTokenProviders 注册了
// DataProtectorTokenProvider<NaturalPerson>，它依赖 IDataProtectionProvider，
// 缺失会导致 host.Build() 阶段抛 InvalidOperationException。这里显式补上。
builder.Services.AddDataProtection();

// RADIUS 认证集成（共享数据库进程内验证）。
builder.Services.AddScoped<IPasswordAuthenticator, IdentityPasswordAuthenticator>();
builder.Services.AddScoped<IMacAuthenticator, DeviceMacAuthenticator>();

// 认证主体（按顺序尝试：MAB → MS-CHAPv2 → PAP）。
// MAB 必须排第一：消费级 AP 把 MAB 实现成 PAP（User-Name 与 User-Password 都是同一个 MAC），
// 若 PAP 在前，这类请求会被 PAP 先领走 —— 结果要么按客户端策略被拒（PAP 未允许），
// 要么拿 MAC 当用户名去身份库查用户而失败。
builder.Services.AddScoped<IRadiusAuthenticator, MacAuthenticator>();
builder.Services.AddScoped<IRadiusAuthenticator, MsChapV2Authenticator>();
builder.Services.AddScoped<IRadiusAuthenticator, PapAuthenticator>();

// NAS 客户端解析器。
builder.Services.AddScoped<IRadiusClientResolver, RadiusClientResolver>();

// EAP/PEAP 多轮认证。
builder.Services.AddSingleton<EapSessionStore>(sp =>
{
    var options = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<RadiusServerOptions>>().Value;
    byte[]? signingKey = string.IsNullOrEmpty(options.StateSigningKey)
        ? null
        : System.Text.Encoding.UTF8.GetBytes(options.StateSigningKey);
    return new EapSessionStore(signingKey: signingKey);
});
builder.Services.AddScoped<EapSessionManager>();

// RADIUS 认证响应缓存（重传去重，RFC 2865 §2.5）。singleton：跨请求共享缓存，无 scoped 依赖。
builder.Services.AddSingleton<RadiusResponseCache>(sp =>
{
    var options = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<RadiusServerOptions>>().Value;
    return new RadiusResponseCache(options.ResponseCacheTtlSeconds);
});

// RADIUS 计费存储（scoped，依赖 RadiusDbContext，持久化到 AccountingSession 表）。
builder.Services.AddScoped<AlphaId.RadiusService.Accounting.IRadiusAccountingStore, AlphaId.RadiusService.Accounting.EfRadiusAccountingStore>();

// RADIUS 认证日志存储（scoped，依赖 RadiusDbContext，持久化到 RadiusAuthLog 表）。
builder.Services.AddScoped<AlphaId.RadiusService.Accounting.IRadiusAuthLogStore, AlphaId.RadiusService.Accounting.EfRadiusAuthLogStore>();

// RADIUS 认证会话存储（scoped，依赖 RadiusDbContext，持久化 Class 与主体关联）。
builder.Services.AddScoped<AlphaId.RadiusService.Accounting.IRadiusAuthSessionStore, AlphaId.RadiusService.Accounting.EfRadiusAuthSessionStore>();

// RADIUS 主体解析（认证/配额归属到 NaturalPerson.Id；MAB 取设备归属人）。
builder.Services.AddScoped<AlphaId.RadiusService.Accounting.IRadiusSubjectResolver, AlphaId.RadiusService.Accounting.EfRadiusSubjectResolver>();

// RADIUS 配额判定（认证时按自然月上下行用量判定放行 / 拒绝 / 限速 / 仅留认证页）。
builder.Services.AddScoped<AlphaId.RadiusService.Quota.IRadiusQuotaEvaluator, AlphaId.RadiusService.Quota.EfRadiusQuotaEvaluator>();

// 动态授权（RFC 5176 CoA / Disconnect）发送器（无状态，singleton）。
builder.Services.AddSingleton<AlphaId.Radius.CoA.IRadiusDynamicAuthorizationSender>(sp =>
{
    var radiusOptions = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<RadiusServerOptions>>().Value;
    return new AlphaId.Radius.CoA.RadiusDynamicAuthorizationSender(
        radiusOptions.DynamicAuthorizationTimeoutMilliseconds,
        radiusOptions.DynamicAuthorizationAttempts);
});

// 配额超限执行：队列（singleton）、协调器、处理器、后台消费者与周期巡检。
builder.Services.AddSingleton<AlphaId.RadiusService.Enforcement.IRadiusEnforcementQueue, AlphaId.RadiusService.Enforcement.RadiusEnforcementQueue>();
builder.Services.AddScoped<AlphaId.RadiusService.Enforcement.IRadiusQuotaEnforcementCoordinator, AlphaId.RadiusService.Enforcement.EfRadiusQuotaEnforcementCoordinator>();
builder.Services.AddScoped<AlphaId.RadiusService.Enforcement.IRadiusEnforcementProcessor, AlphaId.RadiusService.Enforcement.EfRadiusEnforcementProcessor>();
builder.Services.AddScoped<AlphaId.RadiusService.Enforcement.IRadiusMaintenanceService, AlphaId.RadiusService.Enforcement.RadiusMaintenanceService>();
builder.Services.AddHostedService<AlphaId.RadiusService.Enforcement.RadiusEnforcementHostedService>();
builder.Services.AddHostedService<AlphaId.RadiusService.Enforcement.RadiusMaintenanceHostedService>();

// PEAP 证书策略：根据配置选择自签名（开发）或证书库/PFX（生产）。
builder.Services.AddSingleton<ICertificateProvider>(sp =>
{
    var certOptions = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<PeapCertificateOptions>>().Value;
    return string.Equals(certOptions.Source, "Store", StringComparison.OrdinalIgnoreCase)
        ? new StoreCertificateProvider(
            sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<PeapCertificateOptions>>(),
            sp.GetRequiredService<IHostEnvironment>())
        : new SelfSignedCertificateProvider();
});

// RADIUS UDP 服务器（常驻后台服务）。
builder.Services.AddSingleton<RadiusUdpServer>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<RadiusUdpServer>());

// RADIUS 计费 UDP 服务器（常驻后台服务，监听 1813）。
builder.Services.AddSingleton<RadiusAccountingServer>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<RadiusAccountingServer>());

// Windows 服务 / systemd 承载。
builder.Services.AddWindowsService();
builder.Services.AddSystemd();

IHost host = builder.Build();
await host.RunAsync();
