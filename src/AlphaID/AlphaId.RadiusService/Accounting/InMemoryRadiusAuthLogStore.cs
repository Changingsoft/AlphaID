using AlphaId.Radius.Accounting;
using System.Collections.Concurrent;
using System.Net;

namespace AlphaId.RadiusService.Accounting;

/// <summary>
/// 内存认证日志存储：把认证日志保存在内存列表中，用于测试与演示，不真正持久化。
/// </summary>
/// <remarks>
/// 提供 <see cref="Records"/> 供测试断言。生产环境使用 EF Core 持久化实现
/// （<see cref="EfRadiusAuthLogStore"/>）。
/// </remarks>
public sealed class InMemoryRadiusAuthLogStore : IRadiusAuthLogStore
{
    private readonly ConcurrentQueue<AuthLogRecord> _records = new();

    /// <summary>已记录的认证日志条目。</summary>
    public IReadOnlyList<AuthLogRecord> Records => _records.ToArray();

    /// <inheritdoc />
    public Task RecordAsync(
        RadiusAuthenticationMethod authMethod,
        AlphaId.Radius.RadiusClient client,
        IPAddress sourceIp,
        string? userName,
        string? callingStationId,
        bool succeeded,
        string? failureReason,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        _records.Enqueue(new AuthLogRecord(authMethod, client, sourceIp, userName, callingStationId, succeeded, failureReason));
        return Task.CompletedTask;
    }
}

/// <summary>
/// 一条已记录的认证日志条目。
/// </summary>
public sealed record AuthLogRecord(
    RadiusAuthenticationMethod AuthMethod,
    AlphaId.Radius.RadiusClient Client,
    IPAddress SourceIp,
    string? UserName,
    string? CallingStationId,
    bool Succeeded,
    string? FailureReason);
