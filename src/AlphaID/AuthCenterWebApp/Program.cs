using AlphaId.EntityFramework.IdSubjects;
using AlphaId.PlatformServices.Aliyun;
using AlphaIdPlatform;
using AlphaIdPlatform.Debugging;
using AlphaIdPlatform.Identity;
using AlphaIdPlatform.Platform;
using AspNetWebLib;
using AspNetWebLib.RazorPages;
using AuthCenterWebApp;
using AuthCenterWebApp.Middlewares;
using AuthCenterWebApp.Services;
using AuthCenterWebApp.Services.Authorization;
using AuthCenterWebApp.Services.WechatMp;
using ChineseName;
using Duende.IdentityModel;
using Duende.IdentityServer;
using Duende.IdentityServer.Configuration;
using Duende.IdentityServer.EntityFramework.Stores;
using Duende.IdentityServer.ResponseHandling;
using Duende.IdentityServer.Services;
using IdSubjects;
using IdSubjects.SecurityAuditing;
using Lazy.Captcha.Core;
using Lazy.Captcha.Core.Generator;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi.Models;
using Newtonsoft.Json;
using Serilog;
using Serilog.Events;
using Serilog.Sinks.MSSqlServer;
using System.Data;
using System.Globalization;
using System.Reflection;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Westwind.AspNetCore.Markdown;
using IEventSink = Duende.IdentityServer.Services.IEventSink;

// ReSharper disable All


var builder = WebApplication.CreateBuilder(args);

#region 日志
builder.Host.UseSerilog((ctx, configuration) =>
{
    configuration
        .ReadFrom.Configuration(ctx.Configuration)
        .Enrich.FromLogContext()
        .WriteTo.Console(
            outputTemplate:
            "[{Timestamp:HH:mm:ss} {Level} {EventId}] {SourceContext}{NewLine}{Message:lj}{NewLine}{Exception}{NewLine}")
        .WriteTo.Logger(lc =>
        {
            lc.ReadFrom.Configuration(ctx.Configuration);
            lc.Filter.ByIncludingOnly(log =>
                {
                    if (log.Properties.TryGetValue("SourceContext", out var pv))
                    {
                        var source = JsonConvert.DeserializeObject<string>(pv.ToString());
                        if (source == "Duende.IdentityServer.Events.DefaultEventService" ||
                            source == "IdSubjects.SecurityAuditing.DefaultEventService")
                        {
                            return true;
                        }
                    }

                    return false;
                })
                .WriteTo.MSSqlServer(
                    builder.Configuration.GetConnectionString("DefaultConnection"),
                    sinkOptions: new MSSqlServerSinkOptions() { TableName = "AuditLog" },
                    columnOptions: new ColumnOptions()
                    {
                        AdditionalColumns =
                        [
                            new SqlColumn("EventId", SqlDbType.Int) { PropertyName = "EventId.Id" },
                            new SqlColumn("Source", SqlDbType.NVarChar) { PropertyName = "SourceContext" }
                        ]
                    }
                );
        });
    if (OperatingSystem.IsWindows())
    {
        configuration.WriteTo.EventLog(".NET Runtime", restrictedToMinimumLevel: LogEventLevel.Information);
    }
});
#endregion

#region 区域和本地化
//程序资源
builder.Services.AddLocalization(options => options.ResourcesPath = "Resources");
builder.Services.Configure<RequestLocalizationOptions>(options =>
{
    var supportedCultures = new[]
    {
        new CultureInfo("en-US"),
        new CultureInfo("zh-CN")
    };
    options.DefaultRequestCulture = new RequestCulture(culture: builder.Configuration["DefaultCulture"]!,
        uiCulture: builder.Configuration["DefaultCulture"]!);
    options.SupportedCultures = supportedCultures;
    options.SupportedUICultures = supportedCultures;
    // 顺序即优先级：显式查询串 > 手动切换的 Cookie > 账户 locale 声明 > 浏览器 Accept-Language。
    // 必须显式重建列表：默认是 [QueryString, Cookie, AcceptLanguageHeader]，
    // 用 Insert(1, ...) 会把 Cookie 挤到用户声明之后，导致切换语言不生效。
    options.RequestCultureProviders.Clear();
    options.RequestCultureProviders.Add(new QueryStringRequestCultureProvider());
    options.RequestCultureProviders.Add(new CookieRequestCultureProvider());
    options.RequestCultureProviders.Add(new UserCultureProvider());
    options.RequestCultureProviders.Add(new AcceptLanguageHeaderRequestCultureProvider());
});
#endregion

#region 产品配置
builder.Services.Configure<ProductInfo>(builder.Configuration.GetSection("ProductInfo"));
builder.Services.Configure<SystemUrlInfo>(builder.Configuration.GetSection("SystemUrl"));
#endregion

#region 配置授权策略
builder.Services.AddAuthorizationBuilder()
    .AddPolicy(AuthorizationConstants.RequireOrganizationOwner, policy => { policy.Requirements.Add(new OrganizationOwnerRequirement()); })
    .AddPolicy(AuthorizationConstants.RequireMembershipScope, policy =>
    {
        policy.AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme);
        policy.RequireAuthenticatedUser();
        policy.RequireClaim("scope", "membership");
        policy.RequireClaim(ClaimTypes.NameIdentifier);
    });
builder.Services.AddScoped<IAuthorizationHandler, OrganizationOwnerRequirementHandler>();
#endregion

#region 配置Razor Pages
builder.Services.AddRazorPages(options =>
    {
        options.Conventions.AuthorizeFolder("/");
        options.Conventions.AuthorizeAreaFolder("Profile", "/");
        options.Conventions.AuthorizeAreaFolder("Settings", "/");
        options.Conventions.AuthorizeAreaFolder("Organization", "/Settings", AuthorizationConstants.RequireOrganizationOwner);

        options.Conventions.Add(new SubjectAnchorRouteModelConvention("/", "People"));
        options.Conventions.Add(new SubjectAnchorRouteModelConvention("/", "Organization"));
    })
    .AddViewLocalization()
    .AddDataAnnotationsLocalization(options =>
    {
        options.DataAnnotationLocalizerProvider = (type, factory) => factory.Create(typeof(SharedResource));
    });
#endregion

builder.Services.AddControllers();

#region Add AlphaIdPlatform.
var platform = builder.Services.AddAlphaIdPlatform();
platform.AddEntityFramework(options =>
{
    options.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection"), sql =>
    {
        sql.UseNetTopologySuite();
    });
});

builder.Services.Configure<IdentityOptions>(builder.Configuration.GetSection("IdentityOptions"));
builder.Services.Configure<PasswordLifetimeOptions>(builder.Configuration.GetSection("PasswordLifetimeOptions"));
builder.Services.Configure<AuditEventsOptions>(builder.Configuration.GetSection("AuditEventsOptions"));
#endregion

#region IdSubjects Identity配置
var identityBuilder = builder.Services.AddIdSubjectsIdentity<NaturalPerson, IdentityRole>()
    .AddDefaultTokenProviders()
    .AddUserStore<NaturalPersonStore>()
    .AddClaimsPrincipalFactory<NaturalPersonClaimsPrincipalFactory>()
    .AddEntityFrameworkStores<AlphaIdIdentityDbContext>();
#endregion

#region 配置身份验证 Authentication
var authBuilder = builder.Services.AddAuthentication();
//添加PreSignUp方案。
authBuilder.AddCookie(AuthenticationDefaults.PreSignUpScheme, options =>
{
    options.ExpireTimeSpan = TimeSpan.FromMinutes(5);
});
authBuilder.AddJwtBearer(options =>
{
    //options.ClaimsIssuer = builder.Configuration["IdpConfig:Issuer"];
    options.Authority = builder.Configuration["IdpConfig:Authority"] ?? throw new InvalidOperationException("必须设置签发机构URL");
    options.TokenValidationParameters.ValidateAudience = false; //不验证Audience
    if (builder.Environment.IsDevelopment())
        options.TokenValidationParameters.ValidateIssuer = false; //开发环境下不验证Issuer。
});
#endregion

#region 配置可选外部登录
var externalLoginsSection = builder.Configuration.GetSection("ExternalLogins");
var weixinLoginSection = externalLoginsSection.GetSection("Weixin");
if (weixinLoginSection.GetValue("Enabled", false))
{
    authBuilder.AddWeixin("wechat", "微信", options =>
    {
        //替换默认的SignInScheme，以便在回调时正确验证。
        options.SignInScheme = IdentityServerConstants.ExternalCookieAuthenticationScheme;
        options.ForwardSignOut = IdentityServerConstants.DefaultCookieAuthenticationScheme;
        options.CallbackPath = "/signin-weixin";
        options.ClientId = weixinLoginSection.GetValue("ClientId", string.Empty)!;
        options.ClientSecret = weixinLoginSection.GetValue("ClientSecret", string.Empty)!;
    });
}

var workWeixinLoginSection = externalLoginsSection.GetSection("WorkWeixin");
if (workWeixinLoginSection.GetValue("Enabled", false))
{
    authBuilder.AddWorkWeixin("signin-workweixin", "企业微信", options =>
    {
        options.SignInScheme = IdentityServerConstants.ExternalCookieAuthenticationScheme;
        options.ForwardSignOut = IdentityServerConstants.DefaultCookieAuthenticationScheme;
        options.CallbackPath = "/signin-workweixin";
        options.ClientId = workWeixinLoginSection.GetValue("ClientId", string.Empty)!;
        options.ClientSecret = workWeixinLoginSection.GetValue("ClientSecret", string.Empty)!;
    });
}

var qqLoginSection = externalLoginsSection.GetSection("QQ");
if (qqLoginSection.GetValue("Enabled", false))
{
    authBuilder.AddQQ("/signin-qq", "QQ", options =>
    {
        options.SignInScheme = IdentityServerConstants.ExternalCookieAuthenticationScheme;
        options.ForwardSignOut = IdentityServerConstants.DefaultCookieAuthenticationScheme;
        options.CallbackPath = "signin-qq";
        options.ClientId = qqLoginSection.GetValue("ClientId", string.Empty)!;
        options.ClientSecret = qqLoginSection.GetValue("ClientSecret", string.Empty)!;
    });
}
#endregion

#region 配置微信公众平台移动端网页授权
builder.Services.Configure<WeixinMpSettings>(builder.Configuration.GetSection("WeixinMpSettings"));
var weixinMpSettings = new WeixinMpSettings();
builder.Configuration.GetSection("WeixinMpSettings").Bind(weixinMpSettings);
if (weixinMpSettings.Enabled)
{
    authBuilder.AddWechatMp(weixinMpSettings.MpName, options =>
    {
        //替换默认的SignInScheme，以便在回调时正确验证。
        options.SignInScheme = IdentityServerConstants.ExternalCookieAuthenticationScheme;
        options.ForwardSignOut = IdentityServerConstants.DefaultCookieAuthenticationScheme;
        //options.CallbackPath = "/signin-weixin";
        options.ClientId = weixinMpSettings.AppId;
        options.ClientSecret = weixinMpSettings.AppSecret;
    });
}
#endregion


//添加邮件发送器。
builder.Services.AddScoped<IEmailSender, SmtpMailSender>()
    .Configure<SmtpMailSenderOptions>(builder.Configuration.GetSection("SmtpMailSenderOptions"));

#region 配置Duende.IdentityServer
builder.Services.AddIdentityServer(options =>
    {
        options.Events.RaiseErrorEvents = true;
        options.Events.RaiseInformationEvents = true;
        options.Events.RaiseFailureEvents = true;
        options.Events.RaiseSuccessEvents = true;

        //unit test with WebApplicationFactory should randomly occur InvalidOperationException, becaouse remove expired session task not started on unit testing.
        //Remove expired sessions when running on Production environment. pass unit test.
        options.ServerSideSessions.RemoveExpiredSessions = builder.Environment.IsProduction();

        // see https://docs.duendesoftware.com/identityserver/v6/fundamentals/resources/
        options.EmitStaticAudienceClaim = true;

        //配置IdP标识
        options.IssuerUri = builder.Configuration["IdPConfig:Issuer"];

        //设置用户显示名称的声明类型。
        options.ServerSideSessions.UserDisplayNameClaimType = JwtClaimTypes.Name;

        //当需要身份验证时显示的登录界面。
        options.UserInteraction.LoginUrl = "/Account/Login";
    })
    .AddConfigurationStore(options =>
    {
        options.ConfigureDbContext = b =>
        {
            b.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection"));
        };
    })
    .AddOperationalStore(options =>
    {
        //当调试模式时，不要启用令牌清理任务。
        //否则单元测试期间会随机导致InvalidOperationException, Not started. Call Start first.
        options.EnableTokenCleanup = !builder.Environment.IsDevelopment();
        options.ConfigureDbContext = b =>
        {
            b.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection"));
        };
    })
    .AddAspNetIdentity<NaturalPerson>()
    .AddResourceOwnerValidator<PersonResourceOwnerPasswordValidator>()
    .AddServerSideSessions<ServerSideSessionStore>()
    .Services.AddTransient<IEventSink, AuditLogEventSink>();

//结对主体标识（Pairwise Subject）签发管道扩展。必须在 AddIdentityServer 之后注册以覆盖默认实现。
builder.Services.AddTransient<IProfileService, PairwiseSubjectProfileService>();
builder.Services.AddTransient<IClaimsService, PairwiseSubjectClaimsService>();
builder.Services.AddTransient<IUserInfoResponseGenerator, PairwiseSubjectUserInfoResponseGenerator>();
builder.Services.AddTransient<IDiscoveryResponseGenerator, PairwiseSubjectDiscoveryResponseGenerator>();
builder.Services.AddTransient<ILogoutNotificationService, PairwiseSubjectLogoutNotificationService>();
#endregion

builder.Services.AddScoped<ChinesePersonNamePinyinConverter>();
builder.Services.AddScoped<ChinesePersonNameFactory>();

//配置登录选项
builder.Services.Configure<LoginOptions>(builder.Configuration.GetSection("LoginOptions"));

// Add Session builder.Services. 
builder.Services.AddSession(options => { options.IdleTimeout = TimeSpan.FromMinutes(20); });

//身份证OCR
builder.Services.AddScoped<IChineseIdCardOcrService, AliyunChineseIdCardOcrService>();

//图形验证码。
builder.Services.AddCaptcha(options =>
{
    options.CaptchaType = CaptchaType.NUMBER;
    options.CodeLength = builder.Configuration.GetValue("Captcha:CodeLength", 4);
    options.ExpirySeconds = builder.Configuration.GetValue("Captcha:ExpirySeconds", 300);
});

builder.Services.AddMarkdown(config =>
{
    config.AddMarkdownProcessingFolder("/docs/");
});

builder.Services.AddMvc();

//反向代理配置
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
    //默认只接受来自本地主机的反向代理。
    //如果系统的网络和反向代理的部署不明确，可按下述清空KnownNetworks和KnownProxies，以接受来自任何反向代理传递的请求。
#if NET10_0
    options.KnownIPNetworks.Clear();
#else
    options.KnownNetworks.Clear();
#endif
    options.KnownProxies.Clear();

});

#region 请求速率限制
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests; //当拒绝时返回429TooManyRequests状态码
    //注意：此处曾有一个名为 "token-endpoint-limit" 的策略，但它从未被任何端点引用——
    //connect/token 由 Duende IdentityServer 映射，没有控制器可挂 [EnableRateLimiting]，
    //该策略因此从未生效，是一段会误导人的死代码，已删除。
    //connect/token 的限速改由 TokenRateLimitMiddleware 承担（其配额可通过配置节覆盖）。
    options.AddPolicy("ip-fixed", httpContext =>
    {
        var ip = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        return RateLimitPartition.GetFixedWindowLimiter(ip, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 100, // 每窗口允许的请求数
            Window = TimeSpan.FromMinutes(1), // 窗口大小
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            QueueLimit = 0 // 不排队，超出直接拒绝
        });
    });
});

// /connect/token 的限速配额。做成可配置是为了让集成测试能覆盖成很小的值，
// 否则测试只能去撞生产的 10 次/分钟。
builder.Services.Configure<TokenRateLimitOptions>(
    builder.Configuration.GetSection(TokenRateLimitOptions.SectionName));
#endregion

#region Swagger配置
builder.Services.AddSwaggerGen(options =>
{
    var info = builder.Configuration.GetSection("OpenApiInfo").Get<OpenApiInfo>();
    options.SwaggerDoc("v1", info);
    var xmlFile = $"{Assembly.GetExecutingAssembly().GetName().Name}.xml";
    options.IncludeXmlComments(Path.Combine(AppContext.BaseDirectory, xmlFile));
    options.AddSecurityDefinition("OAuth2", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.OAuth2,
        Flows = new OpenApiOAuthFlows
        {
            AuthorizationCode = new OpenApiOAuthFlow
            {
                AuthorizationUrl = new Uri(builder.Configuration["SwaggerOauthOptions:AuthorizationEndpoint"]!),
                TokenUrl = new Uri(builder.Configuration["SwaggerOauthOptions:TokenEndpoint"]!),
                Scopes = new Dictionary<string, string>
                {
                    { "openid", "获取用户Id标识" },
                    { "profile", "获取用户基本信息" },
                    { "realname", "获取自然人的实名信息" },
                    { "membership", "用户的组织成员身份" }
                }
            }
        }
    });
    options.OperationFilter<SecurityRequirementsOperationFilter>();
});
#endregion

// 当Debug模式时，覆盖先前配置以解除外部依赖
if (builder.Environment.IsDevelopment())
{
    builder.Services.AddScoped<IEmailSender, NopEmailSender>();
    builder.Services.AddScoped<IShortMessageService, NopShortMessageService>();
    builder.Services.AddScoped<IVerificationCodeService, NopVerificationCodeService>();
    builder.Services.AddScoped<IChineseIdCardOcrService, DebugChineseIdCardOcrService>();
}

//配置后阶段
builder.Services.AddSingleton<IPostConfigureOptions<IdentityServerOptions>, PostConfigIdentityServerOptions>();
builder.Services.AddSingleton<IPostConfigureOptions<CookieAuthenticationOptions>, PostConfigIdentityServerOptions>();

var app = builder.Build();

app.UseForwardedHeaders();
app.UseSerilogRequestLogging();
if (app.Environment.IsDevelopment())
{
    app.UseDeveloperExceptionPage();
}
else
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

app.UseMarkdown();
app.UseStaticFiles();
app.UseRouting();
app.UseRateLimiter();
app.UseMiddleware<TokenRateLimitMiddleware>(); //为token终结点启用速率限制。
app.UseIdentityServer(); //内部会调用UseAuthentication。
app.UseAuthorization();
// 必须在认证之后调用，使 UserCultureProvider 能读取用户主体的 locale 声明。
app.UseRequestLocalization();
app.UseSwagger(options => { options.RouteTemplate = "api-docs/{documentName}/docs.json"; });
app.UseSwaggerUI(options =>
{
    options.SwaggerEndpoint("/api-docs/v1/docs.json",
        $"{app.Configuration["OpenApiInfo:Title"]} {app.Configuration["OpenApiInfo:Version"]}");
    options.DocumentTitle = app.Configuration["OpenApiInfo:Title"];
    options.RoutePrefix = "api-docs";
    options.InjectStylesheet("/swagger-ui/custom.css");
    options.OAuthScopes("openid", "profile", "membership");
    options.OAuthUsePkce();
    options.OAuthClientId(app.Configuration["SwaggerOauthOptions:ClientId"]!);
    options.OAuthClientSecret(app.Configuration["SwaggerOauthOptions:ClientSecret"]!);
});
app.UseSession();
//验证码图片端点。id 用于区分验证码实例（存储键），须与各页面的 CaptchaId 一致。
app.MapGet("/captcha", (string? id, [FromServices] ICaptcha captcha, HttpContext httpContext) =>
{
    httpContext.Response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
    httpContext.Response.Headers.Pragma = "no-cache";
    CaptchaData data = captcha.Generate(id ?? "default");
    return Results.File(data.Bytes, "image/png");
});
app.MapRazorPages();
app.MapControllers();

await app.RunAsync();

namespace AuthCenterWebApp
{
    /// <summary>
    /// for Testing.
    /// </summary>
    public class Program
    {
    }
}