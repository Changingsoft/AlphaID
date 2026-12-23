namespace AlphaId.RadiusService.Enforcement;

/// <summary>
/// 配额超限执行任务队列：计费链路只负责占用并投递任务，实际 UDP 发送由后台消费者执行，
/// 避免在网络等待（超时 / 重试）时阻塞 Accounting-Response。
/// </summary>
public interface IRadiusEnforcementQueue
{
    /// <summary>投递一个执行任务。</summary>
    void Enqueue(RadiusEnforcementJob job);

    /// <summary>读取全部任务（供后台消费者使用）。</summary>
    IAsyncEnumerable<RadiusEnforcementJob> ReadAllAsync(CancellationToken cancellationToken);
}
