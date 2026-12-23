using AlphaId.Radius;
using AlphaId.Radius.Accounting;
using System.Collections.Concurrent;

namespace AlphaId.RadiusService.Accounting;

/// <summary>
/// 内存计费存储：把计费记录保存在内存列表中，用于测试与演示，不真正持久化。
/// </summary>
/// <remarks>
/// 提供 <see cref="Records"/> 供测试断言，以及 <see cref="Recorded"/> 事件供监听。
/// 生产环境应替换为 EF Core 持久化实现（后续步骤）。
/// </remarks>
public sealed class InMemoryRadiusAccountingStore : IRadiusAccountingStore
{
    private readonly ConcurrentQueue<AccountingRecord> _records = new();

    /// <summary>已记录的计费条目（含 NAS IP）。</summary>
    public IReadOnlyList<AccountingRecord> Records => _records.ToArray();

    /// <summary>每处理一条计费记录时触发（参数为记录项）。</summary>
    public event Action<AccountingRecord>? Recorded;

    /// <inheritdoc />
    public Task RecordAsync(RadiusAccountingRequest request, RadiusClient client, System.Net.IPAddress nasIpAddress, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var record = new AccountingRecord(request, nasIpAddress);
        _records.Enqueue(record);
        Recorded?.Invoke(record);
        return Task.CompletedTask;
    }
}

/// <summary>
/// 一条已记录的计费条目。
/// </summary>
/// <param name="Request">计费请求上下文。</param>
/// <param name="NasIpAddress">发起请求的 NAS 客户端 IP。</param>
public sealed record AccountingRecord(RadiusAccountingRequest Request, System.Net.IPAddress NasIpAddress);
