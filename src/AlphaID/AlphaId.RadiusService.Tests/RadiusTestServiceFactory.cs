using AlphaId.Radius;
using AlphaId.Radius.Authentication;
using AlphaId.RadiusService.Accounting;
using AlphaId.RadiusService.Eap;
using AlphaId.RadiusService.Quota;
using AlphaId.RadiusService.Security;
using Microsoft.Extensions.DependencyInjection;

namespace AlphaId.RadiusService.Tests;

/// <summary>
/// 测试辅助：构造一个真实 <see cref="IServiceScopeFactory"/>，按生产环境一致的生命周期
/// 注册 RADIUS 认证依赖（EapSessionStore 为 singleton、其余 scoped），供
/// <see cref="RadiusUdpServer"/> 在每报文 scope 内解析依赖。
/// </summary>
internal static class RadiusTestServiceFactory
{
    /// <summary>
    /// 构建用于测试的服务提供器工厂。EAP 会话存储（singleton）在多次调用间共享，
    /// 以支撑 PEAP 多轮认证跨报文的会话状态复用。
    /// </summary>
    public static (IServiceScopeFactory ScopeFactory, EapSessionStore SessionStore) Build(
        RadiusClient client,
        IPasswordAuthenticator passwordAuthenticator,
        ICertificateProvider certificateProvider,
        IRadiusAuthenticator[] authenticators,
        IRadiusAccountingStore? accountingStore = null,
        IRadiusAuthLogStore? authLogStore = null,
        IRadiusAuthSessionStore? authSessionStore = null,
        IRadiusSubjectResolver? subjectResolver = null,
        IRadiusQuotaEvaluator? quotaEvaluator = null)
    {
        var services = new ServiceCollection();

        // 日志：EapSessionManager / PeapStateMachine 等依赖 ILogger，测试环境用 NullLogger 兜底，
        // 避免 DI 无法解析 ILogger<T> 导致服务器收包后抛异常、不回包。
        services.AddLogging();

        // NAS 客户端解析器（scoped）。
        services.AddScoped<IRadiusClientResolver>(_ => new InMemoryClientResolver(client));

        // 认证主体（scoped）。
        foreach (IRadiusAuthenticator authenticator in authenticators)
            services.AddScoped<IRadiusAuthenticator>(_ => authenticator);

        // 计费存储（scoped）。默认内存桩，测试可注入自定义实例以断言。
        services.AddScoped<IRadiusAccountingStore>(_ => accountingStore ?? new InMemoryRadiusAccountingStore());

        // 认证日志存储（scoped）。默认内存桩，测试可注入自定义实例以断言。
        services.AddScoped<IRadiusAuthLogStore>(_ => authLogStore ?? new InMemoryRadiusAuthLogStore());

        // 认证会话存储（scoped）。默认内存桩，测试可注入自定义实例以断言下发的 Class。
        services.AddScoped<IRadiusAuthSessionStore>(_ => authSessionStore ?? new InMemoryRadiusAuthSessionStore());

        // 主体解析（scoped）。默认内存桩返回 null（视为未识别主体）。
        services.AddScoped<IRadiusSubjectResolver>(_ => subjectResolver ?? new InMemoryRadiusSubjectResolver());

        // 配额判定（scoped）。默认内存桩始终放行且不附加属性。
        services.AddScoped<IRadiusQuotaEvaluator>(_ => quotaEvaluator ?? new InMemoryRadiusQuotaEvaluator());

        // EAP 会话存储（singleton，跨多轮报文共享会话状态）。
        var sessionStore = new EapSessionStore();
        services.AddSingleton(sessionStore);

        // EAP 会话管理器（scoped，依赖 scoped 的 IPasswordAuthenticator）。
        services.AddScoped<IPasswordAuthenticator>(_ => passwordAuthenticator);
        services.AddSingleton(certificateProvider);
        services.AddScoped<EapSessionManager>();

        ServiceProvider provider = services.BuildServiceProvider();
        return (provider.GetRequiredService<IServiceScopeFactory>(), sessionStore);
    }

    private sealed class InMemoryClientResolver(RadiusClient client) : IRadiusClientResolver
    {
        public Task<RadiusClient?> ResolveAsync(System.Net.IPAddress remoteIp, CancellationToken cancellationToken = default)
            => Task.FromResult<RadiusClient?>(client.Matches(remoteIp) ? client : null);
    }
}
