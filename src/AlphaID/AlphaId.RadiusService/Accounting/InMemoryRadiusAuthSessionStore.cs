using AlphaId.Radius;
using AlphaId.Radius.Accounting;
using System.Collections.Concurrent;

namespace AlphaId.RadiusService.Accounting;

/// <summary>
/// 内存认证会话存储：把认证会话保存在内存列表中，用于测试与演示，不真正持久化。
/// </summary>
public sealed class InMemoryRadiusAuthSessionStore : IRadiusAuthSessionStore
{
    private readonly ConcurrentQueue<RadiusAuthSession> _sessions = new();

    /// <summary>已记录的认证会话。</summary>
    public IReadOnlyList<RadiusAuthSession> Sessions => _sessions.ToArray();

    /// <inheritdoc />
    public Task<string> CreateAsync(
        RadiusClient client,
        RadiusAuthenticationMethod authMethod,
        string? userName,
        string? callingStationId,
        string? subjectId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);

        string authClass = RadiusAuthSession.NewAuthClass();
        _sessions.Enqueue(new RadiusAuthSession(
            authClass,
            client.Id,
            authMethod,
            userName,
            callingStationId,
            subjectId,
            DateTimeOffset.UtcNow));
        return Task.FromResult(authClass);
    }
}
