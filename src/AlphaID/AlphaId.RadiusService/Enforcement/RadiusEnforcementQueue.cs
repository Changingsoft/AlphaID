using System.Threading.Channels;

namespace AlphaId.RadiusService.Enforcement;

/// <summary>
/// 基于 <see cref="Channel{T}"/> 的进程内配额执行队列（singleton）。
/// </summary>
/// <remarks>
/// 每个实例各自持有队列：任务只由成功占用执行权的实例投递并由本实例消费；
/// 实例异常导致任务丢失时，由周期巡检回收超时占用并重新投递。
/// </remarks>
public sealed class RadiusEnforcementQueue : IRadiusEnforcementQueue
{
    private readonly Channel<RadiusEnforcementJob> _channel = Channel.CreateUnbounded<RadiusEnforcementJob>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });

    /// <inheritdoc />
    public void Enqueue(RadiusEnforcementJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        _channel.Writer.TryWrite(job);
    }

    /// <inheritdoc />
    public IAsyncEnumerable<RadiusEnforcementJob> ReadAllAsync(CancellationToken cancellationToken)
        => _channel.Reader.ReadAllAsync(cancellationToken);
}
