using AlphaId.Radius.Accounting;

namespace AlphaId.RadiusService.Accounting;

/// <summary>
/// 内存主体解析器：用于测试与演示。默认始终返回 null（视为未识别主体）；
/// 可通过构造参数注入自定义解析逻辑。
/// </summary>
public sealed class InMemoryRadiusSubjectResolver : IRadiusSubjectResolver
{
    private readonly Func<RadiusAuthenticationMethod, string?, string?, string?>? _resolve;

    /// <summary>
    /// 创建内存主体解析器。
    /// </summary>
    /// <param name="resolve">自定义解析函数；为 null 时始终返回 null。</param>
    public InMemoryRadiusSubjectResolver(Func<RadiusAuthenticationMethod, string?, string?, string?>? resolve = null)
    {
        _resolve = resolve;
    }

    /// <inheritdoc />
    public Task<string?> ResolveAsync(
        RadiusAuthenticationMethod authMethod,
        string? userName,
        string? callingStationId,
        CancellationToken cancellationToken = default)
        => Task.FromResult(_resolve?.Invoke(authMethod, userName, callingStationId));
}
