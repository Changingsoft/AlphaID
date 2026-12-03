using AlphaId.Radius.Accounting;

namespace AlphaId.RadiusService.Accounting;

/// <summary>
/// RADIUS 计费存储抽象。负责持久化 Accounting-Request 携带的会话计费信息。
/// </summary>
/// <remarks>
/// <para>
/// 计费请求按 <see cref="AccountingStatusType"/> 分为几类事件，各自对应一个方法：
/// Start（会话开始）、InterimUpdate（周期性更新）、Stop（会话结束）、
/// AccountingOn/AccountingOff（NAS 启停通知）。
/// </para>
/// <para>
/// 该接口是 scoped 生命周期（最终依赖 DbContext），实现见
/// <see cref="InMemoryRadiusAccountingStore"/>（测试/演示桩）。生产实现可替换为
/// EF Core 持久化到计费会话表。
/// </para>
/// </remarks>
public interface IRadiusAccountingStore
{
    /// <summary>
    /// 处理一个计费请求，根据其 <see cref="AccountingStatusType"/> 分发到对应逻辑。
    /// </summary>
    /// <param name="request">计费请求上下文。</param>
    /// <param name="nasIpAddress">发起请求的 NAS 客户端 IP。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    Task RecordAsync(RadiusAccountingRequest request, System.Net.IPAddress nasIpAddress, CancellationToken cancellationToken = default);
}
